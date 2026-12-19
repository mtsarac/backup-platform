using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Downloads;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class S3ReadGrantIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly Dictionary<string, string?> Configuration = new()
    {
        ["Backups:S3:AllowedPrivateNetworks:0"] = "127.0.0.0/8",
        ["Backups:S3:AllowedPrivateNetworks:1"] = "::1/128"
    };

    private static HttpClient S3Http() => new();

    private static async Task CreateBucketAsync(HttpClient s3, S3TargetServer target, string bucket, TenantId tenant, Guid connectionId)
    {
        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var now = DateTimeOffset.UtcNow;
        using var response = await s3.PutAsync(S3Presigner.Presign(options, credential, HttpMethod.Put, null, null, now.AddMinutes(5), now), null);
        Assert.True(response.IsSuccessStatusCode, "The S3 bucket could not be created.");
    }

    private static async Task<Guid> AddS3ConnectionAsync(PostgreSqlFixture fixture, IServiceProvider services, TenantId tenant,
        S3TargetServer target, string bucket, Func<PlatformDbContext, Guid, Task>? afterSave = null)
    {
        var connectionId = Guid.NewGuid();
        await using var db = fixture.CreatePlatformContext();
        var now = DateTimeOffset.UtcNow;
        var connection = new StorageConnection(connectionId, tenant, "Direct S3", StorageProviderTypes.S3,
            StorageOwnership.TenantManaged, StorageQuotaScopes.Tenant, new Dictionary<string, string>
            {
                ["endpoint"] = target.Endpoint.ToString(),
                ["bucket"] = bucket,
                ["region"] = "us-east-1"
            }, true, now);
        connection.AttachSecret($"sc-{connectionId:N}-secret", ["accessKey", "secretKey"], now);
        db.StorageConnections.Add(connection);
        await db.SaveChangesAsync();
        if (afterSave is not null) await afterSave(db, connectionId);
        var secrets = services.GetRequiredService<ISecretStore>();
        await secrets.SetAsync(new SecretReference($"sc-{connectionId:N}-secret"),
            new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["accessKey"] = target.AccessKey,
                ["secretKey"] = target.SecretKey
            })), default);
        return connectionId;
    }

    private static async Task AssertReadOnlyAsync(HttpClient s3, TaskStorageAccessResponse access, byte[] payload)
    {
        Assert.Null(access.AccessKey);
        Assert.Null(access.SecretKey);
        Assert.Null(access.SessionToken);
        Assert.Null(access.Configuration);
        Assert.False(string.IsNullOrWhiteSpace(access.GetUrl));
        Assert.False(string.IsNullOrWhiteSpace(access.HeadUrl));

        using (var read = await s3.GetAsync(new Uri(access.GetUrl!)))
        {
            Assert.True(read.IsSuccessStatusCode, $"The read grant was refused: {read.StatusCode}.");
            Assert.Equal(payload, await read.Content.ReadAsByteArrayAsync());
        }
        using (var head = await s3.SendAsync(new HttpRequestMessage(HttpMethod.Head, new Uri(access.HeadUrl!))))
        {
            Assert.True(head.IsSuccessStatusCode, $"The head grant was refused: {head.StatusCode}.");
            Assert.Equal(payload.Length, head.Content.Headers.ContentLength);
        }
        foreach (var url in new[] { access.GetUrl!, access.HeadUrl! })
        {
            using (var put = await s3.PutAsync(new Uri(url), new ByteArrayContent([1])))
                Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
            using (var delete = await s3.DeleteAsync(new Uri(url)))
                Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        }
    }

    private static async Task AssertIssuedAuditAsync(PostgreSqlFixture fixture, TenantId tenant, string operation,
        string secret)
    {
        await using var db = fixture.CreatePlatformContext();
        var entry = Assert.Single(await db.AuditEvents.AsNoTracking()
            .Where(item => item.TenantId == tenant && item.Action == AuditActions.AgentAccessGrantIssued)
            .ToListAsync());
        Assert.Contains(operation, entry.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, entry.DetailsJson);
        Assert.DoesNotContain("X-Amz-Signature", entry.DetailsJson);
    }

    [Fact]
    public async Task Download_access_grants_only_get_and_head_for_the_session_replica()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = S3Http();
        await using var scenario = await DownloadApiScenario.CreateAsync(fixture, configuration: Configuration);
        var tenant = scenario.Backup.Backup.Setup.Tenant.Id;
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var connectionId = await AddS3ConnectionAsync(fixture, scenario.World.Factory.Services, tenant, target, bucket, (db, id) =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE backup_replicas SET \"StorageProvider\" = 's3', \"StorageTarget\" = {id.ToString("D")}, \"StorageConnectionId\" = {id} WHERE \"Id\" = {scenario.ReplicaId}"));
        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var now = DateTimeOffset.UtcNow;
        using (var seeded = await s3.PutAsync(
            S3Presigner.Presign(options, credential, HttpMethod.Put, new StorageObjectKey(scenario.Accepted.Key), null, now.AddMinutes(5), now),
            new ByteArrayContent(scenario.Bytes)))
            Assert.True(seeded.IsSuccessStatusCode, "The source object could not be seeded.");

        using (var heartbeat = await scenario.World.HeartbeatAsync(scenario.Backup.Agent))
            Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        using (var capability = await scenario.World.SyncCapabilitiesAsync(scenario.Backup.Agent, AgentWorld.CapabilitySnapshot(
            AgentWorld.CapabilityReport(DownloadTaskTypes.Capability), AgentWorld.CapabilityReport(TaskStorageProtocol.DirectCapability))))
            Assert.Equal(HttpStatusCode.OK, capability.StatusCode);

        using var createdResponse = await scenario.CreateRawAsync();
        Assert.True(createdResponse.StatusCode == HttpStatusCode.OK, await createdResponse.Content.ReadAsStringAsync());
        var created = await createdResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(created.GetProperty("direct").GetBoolean());
        var session = await scenario.Store().GetAsync(tenant, created.GetProperty("sessionId").GetGuid(), default);
        Assert.NotNull(session);
        var task = await DownloadAgentApiTests.ClaimAsync(scenario);
        var lease = task.GetProperty("leaseToken").GetGuid();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/downloads/{session!.Id}/storage/access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Backup.Agent.CredentialId, scenario.Backup.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        using var response = await scenario.World.Anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var access = (await response.Content.ReadFromJsonAsync<TaskStorageAccessResponse>())!;
        await AssertReadOnlyAsync(s3, access, scenario.Bytes);
        await AssertIssuedAuditAsync(fixture, tenant, "Download", target.SecretKey);
    }

    [Fact]
    public async Task Restore_access_grants_only_get_and_head_for_the_restore_replica()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = S3Http();
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture, configuration: Configuration);
        var tenant = scenario.Backup.Setup.Tenant.Id;
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var backup = await scenario.AcceptBackupAsync();
        var replica = RetentionApiSupport.ReplicaOf(await scenario.ArtifactAsync(backup.ArtifactId));
        var replicaId = replica.GetProperty("id").GetGuid();
        var key = replica.GetProperty("key").GetString()!;
        var connectionId = await AddS3ConnectionAsync(fixture, scenario.World.Factory.Services, tenant, target, bucket, (db, id) =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE backup_replicas SET \"StorageProvider\" = 's3', \"StorageTarget\" = {id.ToString("D")}, \"StorageConnectionId\" = {id} WHERE \"Id\" = {replicaId}"));
        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var now = DateTimeOffset.UtcNow;
        var payload = System.Text.Encoding.UTF8.GetBytes("restored artifact");
        using (var seeded = await s3.PutAsync(
            S3Presigner.Presign(options, credential, HttpMethod.Put, new StorageObjectKey(key), null, now.AddMinutes(5), now),
            new ByteArrayContent(payload)))
            Assert.True(seeded.IsSuccessStatusCode, "The source object could not be seeded.");

        await scenario.StartAsync(backup.ArtifactId, key: Guid.NewGuid().ToString("N"));
        var task = await scenario.MustPollRestoreAsync();
        using (var started = await scenario.StartAttemptRawAsync(task))
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/restore-tasks/{task.AttemptId}/storage/access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, task.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.RestoreHeader, task.OperationId.ToString("D"));
        using var response = await scenario.World.Anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var access = (await response.Content.ReadFromJsonAsync<TaskStorageAccessResponse>())!;
        await AssertReadOnlyAsync(s3, access, payload);
        await AssertIssuedAuditAsync(fixture, tenant, "Restore", target.SecretKey);
    }

    [Fact]
    public async Task Replica_repair_source_access_grants_only_get_and_head_for_the_pinned_source_key()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = S3Http();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: Configuration);
        var tenant = scenario.Setup.Tenant.Id;
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var connectionId = await AddS3ConnectionAsync(fixture, scenario.World.Factory.Services, tenant, target, bucket);
        var payload = System.Text.Encoding.UTF8.GetBytes("pinned repair source");
        var sourceKey = "backups/source_FULL.bak";
        var operationId = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var now = scenario.Clock.GetUtcNow();
        var job = await scenario.CreateJobAsync();
        await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        await using (var db = fixture.CreatePlatformContext())
        {
            var artifact = new BackupArtifact(Guid.NewGuid(), tenant, claim.AttemptId, payload.Length,
                Convert.ToHexStringLower(SHA256.HashData(payload)), Convert.ToHexStringLower(SHA256.HashData(payload)),
                "sha256", now, "{}", "{}");
            var source = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, "s3", connectionId.ToString("D"),
                sourceKey, payload.Length, artifact.ArtifactChecksum, "sha256", "Verified", "ReadBack", now, now,
                BackupStorageExecutionLocation.Backend, storageConnectionId: connectionId);
            artifact.AddReplica(source);
            db.BackupArtifacts.Add(artifact);
            db.BackupReplicas.Add(source);
            var operation = new ReplicaRepairOperation(operationId, tenant, artifact.Id, connectionId, "s3", source.Id, now,
                totalBytes: payload.Length);
            operation.Claim(lease, ReplicaRepairOperation.AgentLeaseOwner(scenario.Agent.AgentId), now, TimeSpan.FromMinutes(10));
            operation.SetTargetIntent(source.Id, $"backups/{ManagedBackupLayout.RepairFileName(operationId, lease)}");
            db.ReplicaRepairOperations.Add(operation);
            await db.SaveChangesAsync();
        }
        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var signedAt = DateTimeOffset.UtcNow;
        using (var seeded = await s3.PutAsync(
            S3Presigner.Presign(options, credential, HttpMethod.Put, new StorageObjectKey(sourceKey), null, signedAt.AddMinutes(5), signedAt),
            new ByteArrayContent(payload)))
            Assert.True(seeded.IsSuccessStatusCode, "The source object could not be seeded.");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/replica-repairs/{operationId}/storage/source/access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        using var response = await scenario.World.Anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var access = (await response.Content.ReadFromJsonAsync<TaskStorageAccessResponse>())!;
        await AssertReadOnlyAsync(s3, access, payload);
        var sibling = new Uri(access.GetUrl!.Replace(sourceKey, "backups/sibling_FULL.bak", StringComparison.Ordinal));
        using (var refused = await s3.GetAsync(sibling))
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        await AssertIssuedAuditAsync(fixture, tenant, "ReplicaRepairSource", target.SecretKey);

        using var refusedRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/replica-repairs/{operationId}/storage/source/access");
        refusedRequest.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        refusedRequest.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        refusedRequest.Headers.Add(TaskStorageProtocol.LeaseHeader, Guid.NewGuid().ToString("D"));
        using var refusedResponse = await scenario.World.Anonymous.SendAsync(refusedRequest);
        Assert.Equal(HttpStatusCode.Conflict, refusedResponse.StatusCode);
        await using (var db = fixture.CreatePlatformContext())
        {
            var refusal = Assert.Single(await db.AuditEvents.AsNoTracking()
                .Where(item => item.TenantId == tenant && item.Action == AuditActions.AgentAccessGrantRefused)
                .ToListAsync());
            Assert.Contains("LeaseConflict", refusal.DetailsJson, StringComparison.Ordinal);
            Assert.DoesNotContain(target.SecretKey, refusal.DetailsJson);
            Assert.DoesNotContain("X-Amz-Signature", refusal.DetailsJson);
        }
    }
}
