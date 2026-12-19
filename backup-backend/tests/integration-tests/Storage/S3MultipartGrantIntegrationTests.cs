extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentCore::BackupPlatform.Agent.Core.Tasks;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;
using Xunit;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class S3MultipartGrantIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : AgentCore::BackupPlatform.Agent.Core.Identity.IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task Fresh_backup_uploads_a_bound_multipart_grant_to_a_real_s3_target()
    {
        var s3Target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        var s3Http = new HttpClient();
        using (s3Http)
        {
            var s3Options = new S3StorageOptions(s3Target.Endpoint, bucket, "us-east-1", Guid.NewGuid(), Guid.NewGuid());
            var s3Credential = new S3Credential(s3Target.AccessKey, s3Target.SecretKey);
            var now = DateTimeOffset.UtcNow;
            using (var bucketResponse = await s3Http.PutAsync(
                S3Presigner.Presign(s3Options, s3Credential, HttpMethod.Put, null, null, now.AddMinutes(5), now), null))
                Assert.True(bucketResponse.IsSuccessStatusCode, "The S3 bucket could not be created.");

            await using var scenario = await BackupApiScenario.CreateAsync(fixture, new Dictionary<string, string?>
            {
                ["Backups:S3:AllowedPrivateNetworks:0"] = "127.0.0.0/8",
                ["Backups:S3:AllowedPrivateNetworks:1"] = "::1/128"
            }, kestrel: true);

            var connectionId = Guid.NewGuid();
            await using (var capabilities = fixture.CreatePlatformContext())
            {
                capabilities.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), new TenantId(scenario.Agent.TenantId),
                    "storage.s3", CapabilitySupport.Supported, null, "test", DateTimeOffset.UtcNow));
                await capabilities.SaveChangesAsync();
            }
            await using (var db = fixture.CreatePlatformContext())
            {
                var connection = new StorageConnection(connectionId, scenario.Setup.Tenant.Id, "Direct S3", "s3",
                    StorageOwnership.TenantManaged, "tenant",
                    new Dictionary<string, string>
                    {
                        ["endpoint"] = s3Target.Endpoint.ToString(),
                        ["bucket"] = bucket,
                        ["region"] = "us-east-1"
                    }, true, DateTimeOffset.UtcNow);
                connection.AttachSecret($"sc-{connectionId:N}-secret", ["accessKey", "secretKey"], DateTimeOffset.UtcNow);
                db.StorageConnections.Add(connection);
                await db.SaveChangesAsync();
            }

            var secrets = scenario.World.Factory.Services.GetRequiredService<ISecretStore>();
            await secrets.SetAsync(new SecretReference($"sc-{connectionId:N}-secret"),
                new SecretValue(JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["accessKey"] = s3Target.AccessKey, ["secretKey"] = s3Target.SecretKey
                })), default);

            using var created = await scenario.CreateJobRawAsync(new
            {
                name = "Direct S3 Job", agentId = scenario.Agent.AgentId,
                configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true,
                    Destinations = [BackupTestDestinations.Direct("s3", connectionId, primary: true)],
                    EncryptionPolicy = "Off"
                }
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
            using var startResponse = await scenario.StartRawAsync(jobId, Guid.NewGuid().ToString("N"));
            Assert.True(startResponse.StatusCode == HttpStatusCode.OK, await startResponse.Content.ReadAsStringAsync());
            var runId = AgentWorld.ReadJson(startResponse).GetProperty("id").GetGuid();
            var claim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(claim);

            var agentIdentity = new AgentLocalIdentity(scenario.Agent.AgentId, scenario.World.ServerAddress!,
                Guid.NewGuid(), new AgentStoredCredential(scenario.Agent.CredentialId, scenario.Agent.Secret, 1));
            var credStore = new StaticCredentialStore(agentIdentity);
            using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
            using var http = new HttpClient(handler) { BaseAddress = scenario.World.ServerAddress };
            var factory = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(scenario.World.ServerAddress!), credStore);
            var destination = new BackupDestinationContract
            {
                StorageProvider = "s3",
                StorageConnectionId = connectionId,
                Direct = true
            };
            var taskSnapshot = new BackupTaskSnapshot
            {
                AttemptId = claim.AttemptId,
                TenantId = scenario.Setup.Tenant.Id.Value,
                JobId = jobId,
                RunId = runId,
                LeaseToken = claim.LeaseToken,
                LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
                Configuration = new BackupExecutionConfiguration
                {
                    Database = "master", Host = "sql-server", IntegratedSecurity = true,
                    Destinations = [destination],
                    EncryptionPolicy = "Off"
                }
            };

            var payload = new byte[9 * 1024 * 1024];
            Random.Shared.NextBytes(payload);
            var checksum = ContentChecksum.Sha256(SHA256.HashData(payload));
            var key = new StorageObjectKey(ManagedBackupLayout.AttemptScope(scenario.Setup.Tenant.Id.Value, jobId, runId, claim.AttemptId)
                + "/" + ManagedBackupLayout.StagedFileName("master", DateTimeOffset.UtcNow, Guid.NewGuid()));

            using (var accessRequest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/access", scenario, claim, connectionId))
            using (var accessResponse = await http.SendAsync(accessRequest))
            {
                Assert.Equal(HttpStatusCode.OK, accessResponse.StatusCode);
                Assert.Contains("no-store", accessResponse.Headers.CacheControl?.ToString());
                using var document = JsonDocument.Parse(await accessResponse.Content.ReadAsStringAsync());
                Assert.False(document.RootElement.TryGetProperty("accessKey", out _));
                Assert.False(document.RootElement.TryGetProperty("secretKey", out _));
                Assert.False(document.RootElement.TryGetProperty("sessionToken", out _));
                Assert.False(document.RootElement.TryGetProperty("configuration", out _));
            }

            TaskStorageMultipartStartResponse start;
            using (var intentRequest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/intent", scenario, claim, connectionId))
            {
                intentRequest.Content = JsonContent.Create(new TaskStorageVerifyRequest(payload.Length, checksum.Hex));
                intentRequest.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
                using var intentResponse = await http.SendAsync(intentRequest);
                Assert.Equal(HttpStatusCode.OK, intentResponse.StatusCode);
                start = (await intentResponse.Content.ReadFromJsonAsync<TaskStorageMultipartStartResponse>())!;
            }
            Assert.Equal(key.Value, start.Key);
            Assert.Equal(2, start.PartCount);

            using (var refusedRequest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/parts", scenario, claim, connectionId, key))
            {
                refusedRequest.Content = JsonContent.Create(new TaskStoragePartGrantRequest(start.UploadId, [start.PartCount + 1]));
                using var refusedResponse = await http.SendAsync(refusedRequest);
                Assert.Equal(HttpStatusCode.BadRequest, refusedResponse.StatusCode);
            }
            TaskStoragePartGrant granted;
            using (var grantedRequest = AgentRequest(HttpMethod.Post, $"/api/agent/tasks/{claim.AttemptId}/storage/multipart/parts", scenario, claim, connectionId, key))
            {
                grantedRequest.Content = JsonContent.Create(new TaskStoragePartGrantRequest(start.UploadId, [1]));
                using var grantedResponse = await http.SendAsync(grantedRequest);
                Assert.True(grantedResponse.IsSuccessStatusCode, await grantedResponse.Content.ReadAsStringAsync());
                granted = Assert.Single((await grantedResponse.Content.ReadFromJsonAsync<TaskStoragePartGrantResponse>())!.Parts);
            }
            var grantedUrl = new Uri(granted.Url);
            Assert.True(int.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(grantedUrl.Query)["X-Amz-Expires"]!, System.Globalization.CultureInfo.InvariantCulture) <= 600);
            using (var wrongMethod = await s3Http.GetAsync(grantedUrl))
                Assert.Equal(HttpStatusCode.Forbidden, wrongMethod.StatusCode);
            using (var wrongKeyRequest = new HttpRequestMessage(HttpMethod.Put, new UriBuilder(grantedUrl) { Path = grantedUrl.AbsolutePath + "-other" }.Uri)
                   { Content = new ByteArrayContent([1]) })
            using (var wrongKey = await s3Http.SendAsync(wrongKeyRequest))
                Assert.Equal(HttpStatusCode.Forbidden, wrongKey.StatusCode);

            var provider = factory.CreateBackup(taskSnapshot, destination);
            using var source = new MemoryStream(payload, writable: false);
            var stored = await provider.PutAsync(key, source, new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length),
                null, CancellationToken.None);
            Assert.Equal(payload.Length, stored.SizeBytes);
            var verified = await provider.VerifyAsync(key, new StorageVerificationExpectation(payload.Length, checksum), CancellationToken.None);
            Assert.Equal(StorageVerificationStatus.Verified, verified.Status);

            var objectOptions = new S3StorageOptions(s3Target.Endpoint, bucket, "us-east-1", scenario.Setup.Tenant.Id.Value, connectionId);
            var readUrl = S3Presigner.Presign(objectOptions, s3Credential, HttpMethod.Get, key, null, DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow);
            using var readResponse = await s3Http.GetAsync(readUrl);
            readResponse.EnsureSuccessStatusCode();
            await using var read = await readResponse.Content.ReadAsStreamAsync();
            Assert.Equal(checksum.Hex, Convert.ToHexStringLower(await SHA256.HashDataAsync(read)));
        }
    }

    private static HttpRequestMessage AgentRequest(HttpMethod method, string path, BackupApiScenario scenario, TaskClaim claim, Guid destination, StorageObjectKey? key = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, claim.LeaseToken.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.DestinationHeader, destination.ToString("D"));
        if (key is not null) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
        return request;
    }
}
