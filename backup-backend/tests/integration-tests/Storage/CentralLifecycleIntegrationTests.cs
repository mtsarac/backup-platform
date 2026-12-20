using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Api.Endpoints;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class CentralLifecycleIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task AnUploadedCentralBackupOfANewTenantIsDownloadedSharedRevokedAndDeletedWhileQuotaFollowsIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "central-lifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var configuration = RetentionApiSupport.WorkerConfiguration();
        configuration["Backups:Storage:Central:RootDirectory"] = root;
        configuration["Backups:Storage:Central:AllTenants"] = "true";
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration);
        try
        {
            var tenant = scenario.Setup.Tenant.Id;
            await StorageAreaFixture.BindAsync(fixture, tenant.Value, root);
            await scenario.World.Factory.Services.GetRequiredService<BackupPlatform.Api.Storage.StorageAreaCatalog>().RefreshAsync(default);
            await using (var db = fixture.CreatePlatformContext())
            {
                db.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), tenant,
                    BackupTaskProtocol.CentralUploadCapability, CapabilitySupport.Supported, null, "test", scenario.Clock.GetUtcNow()));
                await db.SaveChangesAsync();
            }
            using var created = await scenario.CreateJobRawAsync(new
            {
                name = "Central lifecycle", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = [BackupTestDestinations.Central()],
                    EncryptionPolicy = "Off"
                }
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var job = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
            var run = await scenario.StartRunAsync(job);
            var claim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(claim);
            var before = await UsedBytesAsync(scenario);

            var data = Enumerable.Range(0, 256 * 1024 + 13).Select(i => (byte)(i * 17 + 3)).ToArray();
            var checksum = Convert.ToHexStringLower(SHA256.HashData(data));
            var key = ManagedBackupLayout.AttemptScope(tenant.Value, job, run, claim.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid());
            using (var upload = new HttpRequestMessage(HttpMethod.Put, $"/api/agent/tasks/{claim.AttemptId}/central-upload") { Content = new ByteArrayContent(data) })
            {
                upload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                upload.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
                upload.Headers.Add("X-Backup-Agent-Protocol", "1.0");
                upload.Headers.Add(TaskStorageProtocol.LeaseHeader, claim.LeaseToken.ToString("D"));
                upload.Headers.Add(TaskStorageProtocol.KeyHeader, key);
                using var uploaded = await scenario.World.Anonymous.SendAsync(upload);
                Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            }
            var stored = Path.Combine(root, "tenants", tenant.Value.ToString("N"), key);
            Assert.Equal(data, await File.ReadAllBytesAsync(stored));

            var completion = scenario.SuccessRequest(claim);
            var replica = completion.Artifact!.Replicas.Single() with { StorageProvider = "central", StorageTarget = "central" };
            using (var completed = await scenario.CompleteRawAsync(claim, completion with { Artifact = completion.Artifact with { Replicas = [replica] } }))
                Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
            var artifact = RetentionApiSupport.ArtifactOf(await scenario.RunAsync(run));
            var artifactId = artifact.GetProperty("id").GetGuid();
            var replicaId = RetentionApiSupport.ReplicaOf(artifact).GetProperty("id").GetGuid();
            Assert.Equal(checksum, artifact.GetProperty("artifactChecksum").GetString());
            Assert.Equal(before + data.Length, await UsedBytesAsync(scenario));

            var artifactPath = $"{scenario.Root}/backup-artifacts/{artifactId}";
            using (var prepared = await scenario.Admin.SendAsync(HttpMethod.Post, artifactPath + "/downloads", new { replicaId }))
            {
                Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
                using var content = await scenario.Admin.GetAsync(AgentWorld.ReadJson(prepared).GetProperty("downloadUrl").GetString()!);
                Assert.Equal(HttpStatusCode.OK, content.StatusCode);
                Assert.Equal(data, await content.Content.ReadAsByteArrayAsync());
            }

            var developer = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));
            Guid shareId;
            using (var share = await scenario.Admin.SendAsync(HttpMethod.Post, artifactPath + "/shares", new { durationHours = 24, reason = "Developer inspection" }))
            {
                Assert.Equal(HttpStatusCode.Created, share.StatusCode);
                shareId = AgentWorld.ReadJson(share).GetProperty("id").GetGuid();
            }
            using (var shared = await developer.SendAsync(HttpMethod.Post, artifactPath + "/downloads", new { shareId }))
            {
                Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
                using var content = await developer.GetAsync(AgentWorld.ReadJson(shared).GetProperty("downloadUrl").GetString()!);
                Assert.Equal(data, await content.Content.ReadAsByteArrayAsync());
            }
            using (var revoked = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/backup-shares/{shareId}/revoke", new { reason = "Inspection complete" }))
                Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
            using (var refused = await developer.SendAsync(HttpMethod.Post, artifactPath + "/downloads", new { shareId }))
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

            using (var deleted = await scenario.Admin.SendAsync(HttpMethod.Delete, artifactPath, null))
                Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
            Assert.Equal(before, await UsedBytesAsync(scenario));
            scenario.Clock.Advance(TimeSpan.FromDays(2));
            await using (var scope = scenario.World.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<BackupRetentionService>().RunCycleAsync(default);

            Assert.False(File.Exists(stored));
            await using (var db = fixture.CreatePlatformContext())
                Assert.Equal(BackupReplicaStatus.Deleted, (await db.BackupReplicas.AsNoTracking().SingleAsync(row => row.Id == replicaId)).Status);
            Assert.Equal(before, await UsedBytesAsync(scenario, await scenario.World.SignInAsync(scenario.Setup.Account)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<long> UsedBytesAsync(BackupApiScenario scenario, BrowserSession? session = null)
    {
        using var response = await (session ?? scenario.Admin).GetAsync(scenario.Root + "/storage-quota");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response).GetProperty("usedBytes").GetInt64();
    }
}
