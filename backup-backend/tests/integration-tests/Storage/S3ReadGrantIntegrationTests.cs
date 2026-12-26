extern alias AgentCore;
extern alias AgentTransport;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentCore::BackupPlatform.Agent.Core.Tasks;
using AgentTransport::BackupPlatform.Agent.Transport;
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

    private static async Task<TaskStorageAccessResponse> ReadAccessAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        foreach (var name in new[] { "accessKey", "secretKey", "sessionToken" })
            Assert.False(document.RootElement.TryGetProperty(name, out _), $"The access response carries {name}.");
        return document.RootElement.Deserialize<TaskStorageAccessResponse>(JsonSerializerOptions.Web)!;
    }

    private static async Task AssertReadOnlyAsync(HttpClient s3, TaskStorageAccessResponse access, byte[] payload)
    {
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
            Assert.True(seeded.IsSuccessStatusCode, $"The source object could not be seeded: {(int)seeded.StatusCode} {await seeded.Content.ReadAsStringAsync()}");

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
        var access = await ReadAccessAsync(response);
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
            Assert.True(seeded.IsSuccessStatusCode, $"The source object could not be seeded: {(int)seeded.StatusCode} {await seeded.Content.ReadAsStringAsync()}");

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
        request.Headers.Add(TaskStorageProtocol.ArtifactHeader, task.ArtifactId.ToString("D"));
        using var response = await scenario.World.Anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var access = await ReadAccessAsync(response);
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
            Assert.True(seeded.IsSuccessStatusCode, $"The source object could not be seeded: {(int)seeded.StatusCode} {await seeded.Content.ReadAsStringAsync()}");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/replica-repairs/{operationId}/storage/source/access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        using var response = await scenario.World.Anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var access = await ReadAccessAsync(response);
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
    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static HttpRequestMessage TargetRequest(HttpMethod method, Guid operationId, string suffix,
        BackupApiScenario scenario, Guid lease, string? key = null)
    {
        var request = new HttpRequestMessage(method, $"/api/agent/replica-repairs/{operationId}/storage/target/{suffix}");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        if (key is not null) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key);
        return request;
    }

    private static async Task<TaskStorageMultipartStartResponse> TargetIntentAsync(HttpClient http, BackupApiScenario scenario,
        Guid operationId, Guid lease, StorageObjectKey key, long sizeBytes, string checksum)
    {
        using var request = TargetRequest(HttpMethod.Post, operationId, "intent", scenario, lease, key.Value);
        request.Content = JsonContent.Create(new TaskStorageVerifyRequest(sizeBytes, checksum));
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TaskStorageMultipartStartResponse>())!;
    }

    private static async Task<TaskStoragePartGrant> TargetPartsAsync(HttpClient http, BackupApiScenario scenario,
        Guid operationId, Guid lease, StorageObjectKey key, string uploadId, int partNumber, string? contentMd5Base64 = null)
    {
        using var request = TargetRequest(HttpMethod.Post, operationId, "multipart/parts", scenario, lease, key.Value);
        request.Content = JsonContent.Create(new TaskStoragePartGrantRequest(uploadId, [partNumber],
            [new TaskStoragePartDigest(partNumber, contentMd5Base64 ?? Convert.ToBase64String(new byte[16]))]));
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single((await response.Content.ReadFromJsonAsync<TaskStoragePartGrantResponse>())!.Parts);
    }

    private static Task<HttpResponseMessage> TargetAbortRawAsync(HttpClient http, BackupApiScenario scenario,
        Guid operationId, Guid lease, StorageObjectKey key, string uploadId)
    {
        var request = TargetRequest(HttpMethod.Post, operationId, "multipart/abort", scenario, lease, key.Value);
        request.Content = JsonContent.Create(new TaskStorageMultipartAbortRequest(uploadId));
        return http.SendAsync(request);
    }

    private static async Task<TaskStorageObjectHeadResponse> TargetHeadAsync(HttpClient http, BackupApiScenario scenario,
        Guid operationId, Guid lease, StorageObjectKey key)
    {
        using var request = TargetRequest(HttpMethod.Post, operationId, "object/head", scenario, lease, key.Value);
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TaskStorageObjectHeadResponse>())!;
    }

    [Fact]
    public async Task Replica_repair_target_writes_only_the_pinned_key_and_aborts_only_its_own_upload()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = S3Http();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: Configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var connectionId = await AddS3ConnectionAsync(fixture, scenario.World.Factory.Services, tenant, target, bucket);
        var payload = Encoding.UTF8.GetBytes("pinned repair target payload");
        var checksum = ContentChecksum.Sha256(SHA256.HashData(payload));
        var sourceKey = "backups/source_FULL.bak";
        var operationId = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var now = scenario.Clock.GetUtcNow();
        var job = await scenario.CreateJobAsync();
        await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        var targetKey = new StorageObjectKey($"backups/{ManagedBackupLayout.RepairFileName(operationId, lease)}");
        await using (var db = fixture.CreatePlatformContext())
        {
            var artifact = new BackupArtifact(Guid.NewGuid(), tenant, claim.AttemptId, payload.Length,
                checksum.Hex, checksum.Hex, "sha256", now, "{}", "{}");
            var source = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, "s3", connectionId.ToString("D"),
                sourceKey, payload.Length, artifact.ArtifactChecksum, "sha256", "Verified", "ReadBack", now, now,
                BackupStorageExecutionLocation.Backend, storageConnectionId: connectionId);
            artifact.AddReplica(source);
            db.BackupArtifacts.Add(artifact);
            db.BackupReplicas.Add(source);
            var operation = new ReplicaRepairOperation(operationId, tenant, artifact.Id, connectionId, "s3", source.Id, now,
                totalBytes: payload.Length);
            operation.Claim(lease, ReplicaRepairOperation.AgentLeaseOwner(scenario.Agent.AgentId), now, TimeSpan.FromMinutes(10));
            operation.SetTargetIntent(source.Id, targetKey.Value);
            db.ReplicaRepairOperations.Add(operation);
            await db.SaveChangesAsync();
        }

        using (var accessRequest = TargetRequest(HttpMethod.Post, operationId, "access", scenario, lease))
        using (var accessResponse = await scenario.World.Anonymous.SendAsync(accessRequest))
        {
            Assert.Equal(HttpStatusCode.OK, accessResponse.StatusCode);
            Assert.Contains("no-store", accessResponse.Headers.CacheControl?.ToString());
            var access = await ReadAccessAsync(accessResponse);
            Assert.Equal(StorageProviderTypes.S3, access.ProviderType);
            Assert.Null(access.Configuration);
            Assert.NotNull(access.ExpiresAt);
        }
        await AssertIssuedAuditAsync(fixture, tenant, "ReplicaRepairTarget", target.SecretKey);

        var siblingKey = new StorageObjectKey($"backups/{ManagedBackupLayout.RepairFileName(Guid.NewGuid(), lease)}");
        using (var siblingRequest = TargetRequest(HttpMethod.Post, operationId, "intent", scenario, lease, siblingKey.Value))
        {
            siblingRequest.Content = JsonContent.Create(new TaskStorageVerifyRequest(payload.Length, checksum.Hex));
            using var siblingResponse = await scenario.World.Anonymous.SendAsync(siblingRequest);
            Assert.Equal(HttpStatusCode.BadRequest, siblingResponse.StatusCode);
        }

        var first = await TargetIntentAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey,
            payload.Length, checksum.Hex);
        Assert.Equal(targetKey.Value, first.Key);
        using (var outOfRangeRequest = TargetRequest(HttpMethod.Post, operationId, "multipart/parts", scenario, lease, targetKey.Value))
        {
            outOfRangeRequest.Content = JsonContent.Create(new TaskStoragePartGrantRequest(first.UploadId, [first.PartCount + 1]));
            using var outOfRange = await scenario.World.Anonymous.SendAsync(outOfRangeRequest);
            Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);
        }
        var payloadMd5 = MD5.HashData(payload);
        var part = await TargetPartsAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey, first.UploadId, 1, Convert.ToBase64String(payloadMd5));
        using (var wrongMethod = await s3.GetAsync(new Uri(part.Url)))
            Assert.Equal(HttpStatusCode.Forbidden, wrongMethod.StatusCode);
        using (var wrongKeyRequest = new HttpRequestMessage(HttpMethod.Put,
                   new UriBuilder(new Uri(part.Url)) { Path = new Uri(part.Url).AbsolutePath + "-other" }.Uri) { Content = new ByteArrayContent([1]) })
        using (var wrongKey = await s3.SendAsync(wrongKeyRequest))
            Assert.Equal(HttpStatusCode.Forbidden, wrongKey.StatusCode);
        using (var upload = new HttpRequestMessage(HttpMethod.Put, new Uri(part.Url)) { Content = new ByteArrayContent(payload) })
        {
            upload.Content.Headers.ContentMD5 = payloadMd5;
            using var uploaded = await s3.SendAsync(upload);
            Assert.True(uploaded.IsSuccessStatusCode, $"The S3 target refused a granted part: {(int)uploaded.StatusCode} {await uploaded.Content.ReadAsStringAsync()}");
        }

        using (var abort = await TargetAbortRawAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey, first.UploadId))
            Assert.Equal(HttpStatusCode.OK, abort.StatusCode);
        Assert.False((await TargetHeadAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey)).Exists);
        using (var partsAfterAbort = TargetRequest(HttpMethod.Post, operationId, "multipart/parts", scenario, lease, targetKey.Value))
        {
            partsAfterAbort.Content = JsonContent.Create(new TaskStoragePartGrantRequest(first.UploadId, [1]));
            using var response = await scenario.World.Anonymous.SendAsync(partsAfterAbort);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        var agentIdentity = new AgentLocalIdentity(scenario.Agent.AgentId, scenario.World.ServerAddress!,
            Guid.NewGuid(), new AgentStoredCredential(scenario.Agent.CredentialId, scenario.Agent.Secret, 1));
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        using var http = new HttpClient(handler) { BaseAddress = scenario.World.ServerAddress };
        var factory = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(scenario.World.ServerAddress!),
            new StaticCredentialStore(agentIdentity));
        var provider = factory.CreateScoped(new DirectStorageScope(
            $"api/agent/replica-repairs/{operationId:D}/storage/target/access", lease, tenant.Value, connectionId, "s3"));
        using (var truncated = new MemoryStream(payload[..^1], writable: false))
            await Assert.ThrowsAnyAsync<StorageException>(() => provider.PutAsync(targetKey, truncated,
                new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length), null, CancellationToken.None));
        Assert.True(await provider.DeleteAsync(targetKey, CancellationToken.None));
        using (var content = new MemoryStream(payload, writable: false))
        {
            var stored = await provider.PutAsync(targetKey, content,
                new StoragePutOptions(StorageOverwritePolicy.Fail, checksum, payload.Length), null, CancellationToken.None);
            Assert.Equal(payload.Length, stored.SizeBytes);
        }
        var verified = await provider.VerifyAsync(targetKey, new StorageVerificationExpectation(payload.Length, checksum), CancellationToken.None);
        Assert.Equal(StorageVerificationStatus.Verified, verified.Status);
        await Assert.ThrowsAsync<StorageException>(() => provider.DeleteAsync(targetKey, CancellationToken.None));

        var completed = await TargetIntentAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey,
            payload.Length, checksum.Hex);
        Assert.True(completed.Completed);
        using (var readRequest = TargetRequest(HttpMethod.Post, operationId, "object/read", scenario, lease, targetKey.Value))
        using (var readResponse = await scenario.World.Anonymous.SendAsync(readRequest))
        {
            Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
            var grant = (await readResponse.Content.ReadFromJsonAsync<TaskStorageObjectReadGrantResponse>())!;
            using var fromTarget = await s3.GetAsync(new Uri(grant.Url));
            fromTarget.EnsureSuccessStatusCode();
            Assert.Equal(payload, await fromTarget.Content.ReadAsByteArrayAsync());
        }
        using (var abortCompleted = await TargetAbortRawAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey, completed.UploadId))
            Assert.Equal(HttpStatusCode.Conflict, abortCompleted.StatusCode);
        Assert.True((await TargetHeadAsync(scenario.World.Anonymous, scenario, operationId, lease, targetKey)).Exists);

        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var signedAt = DateTimeOffset.UtcNow;
        using var read = await s3.GetAsync(S3Presigner.Presign(options, credential, HttpMethod.Get, targetKey, null,
            signedAt.AddMinutes(5), signedAt));
        read.EnsureSuccessStatusCode();
        Assert.Equal(payload, await read.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Replica_deletion_access_grants_only_delete_for_the_exact_replica_key()
    {
        var target = TestContainers.S3TargetServer;
        var bucket = "bp-" + Guid.NewGuid().ToString("N")[..20];
        using var s3 = S3Http();
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, configuration: Configuration, kestrel: true);
        var tenant = scenario.Setup.Tenant.Id;
        await CreateBucketAsync(s3, target, bucket, tenant, Guid.NewGuid());
        var connectionId = await AddS3ConnectionAsync(fixture, scenario.World.Factory.Services, tenant, target, bucket);
        var payload = Encoding.UTF8.GetBytes("pinned deletion replica");
        var key = "backups/managed/replica_FULL.bak";
        var siblingKey = "backups/managed/sibling_FULL.bak";
        var now = scenario.Clock.GetUtcNow();
        var lease = Guid.NewGuid();
        var job = await scenario.CreateJobAsync();
        await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        var replicaId = Guid.NewGuid();
        await using (var db = fixture.CreatePlatformContext())
        {
            var artifact = new BackupArtifact(Guid.NewGuid(), tenant, claim.AttemptId, payload.Length,
                Convert.ToHexStringLower(SHA256.HashData(payload)), Convert.ToHexStringLower(SHA256.HashData(payload)),
                "sha256", now, "{}", "{}");
            var replica = new BackupReplica(replicaId, tenant, artifact.Id, "s3", connectionId.ToString("D"),
                key, payload.Length, artifact.ArtifactChecksum, "sha256", "Verified", "ReadBack", now, now,
                BackupStorageExecutionLocation.Backend, storageConnectionId: connectionId);
            artifact.AddReplica(replica);
            db.BackupArtifacts.Add(artifact);
            db.BackupReplicas.Add(replica);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE backup_replicas
                SET "Status" = 'Deleting', "DeleteRequestedAt" = {now}, "DeleteReason" = 'Manual',
                    "DeleteAfter" = {now}, "DeleteAttempts" = 1, "DeleteLeaseToken" = {lease},
                    "DeleteLeaseOwner" = {"agent:" + scenario.Agent.AgentId.ToString("N")},
                    "DeleteLeaseExpiresAt" = {now.AddMinutes(10)}
                WHERE "Id" = {replicaId}
                """);
        }
        var options = new S3StorageOptions(target.Endpoint, bucket, "us-east-1", tenant.Value, connectionId);
        var credential = new S3Credential(target.AccessKey, target.SecretKey);
        var signedAt = DateTimeOffset.UtcNow;
        foreach (var seededKey in new[] { key, siblingKey })
            using (var seeded = await s3.PutAsync(
                S3Presigner.Presign(options, credential, HttpMethod.Put, new StorageObjectKey(seededKey), null,
                    signedAt.AddMinutes(5), signedAt),
                new ByteArrayContent(payload)))
                Assert.True(seeded.IsSuccessStatusCode, "The replica object could not be seeded.");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/replica-deletions/{replicaId}/storage/access");
        request.Headers.TryAddWithoutValidation("Authorization",
            AgentAuthorizationScheme.FormatHeaderValue(scenario.Agent.CredentialId, scenario.Agent.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        using var response = await scenario.World.Anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var access = await ReadAccessAsync(response);
        Assert.Equal(StorageProviderTypes.S3, access.ProviderType);
        Assert.Null(access.Configuration);
        Assert.False(string.IsNullOrWhiteSpace(access.DeleteUrl));
        await AssertIssuedAuditAsync(fixture, tenant, "ReplicaDeletion", target.SecretKey);

        var deleteUri = new Uri(access.DeleteUrl!);
        using (var put = await s3.PutAsync(deleteUri, new ByteArrayContent([1])))
            Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        using (var get = await s3.GetAsync(deleteUri))
            Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        using (var copyRequest = new HttpRequestMessage(HttpMethod.Put, deleteUri))
        {
            copyRequest.Headers.TryAddWithoutValidation("x-amz-copy-source", "/source/object");
            using var copy = await s3.SendAsync(copyRequest);
            Assert.Equal(HttpStatusCode.Forbidden, copy.StatusCode);
        }
        using (var head = await s3.SendAsync(new HttpRequestMessage(HttpMethod.Head, deleteUri)))
            Assert.Equal(HttpStatusCode.Forbidden, head.StatusCode);
        using (var list = await s3.GetAsync(new UriBuilder(deleteUri) { Query = "list-type=2" }.Uri))
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        var siblingUri = new UriBuilder(deleteUri) { Path = deleteUri.AbsolutePath.Replace(key, siblingKey, StringComparison.Ordinal) }.Uri;
        using (var siblingDelete = await s3.DeleteAsync(siblingUri))
            Assert.Equal(HttpStatusCode.Forbidden, siblingDelete.StatusCode);
        using (var siblingHead = await s3.SendAsync(new HttpRequestMessage(HttpMethod.Head,
                   S3Presigner.Presign(options, credential, HttpMethod.Head, new StorageObjectKey(siblingKey), null,
                       signedAt.AddMinutes(5), signedAt))))
            Assert.True(siblingHead.IsSuccessStatusCode, "A refused delete must not remove the sibling object.");

        var agentIdentity = new AgentLocalIdentity(scenario.Agent.AgentId, scenario.World.ServerAddress!, Guid.NewGuid(),
            new AgentStoredCredential(scenario.Agent.CredentialId, scenario.Agent.Secret, 1));
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        using var http = new HttpClient(handler) { BaseAddress = scenario.World.ServerAddress };
        var factory = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(scenario.World.ServerAddress!),
            new StaticCredentialStore(agentIdentity));
        var provider = factory.CreateScoped(new DirectStorageScope(
            $"api/agent/replica-deletions/{replicaId:D}/storage/access", lease, tenant.Value, connectionId, "s3"));
        Assert.True(await provider.DeleteAsync(new StorageObjectKey(key), CancellationToken.None));
        Assert.False(await provider.ExistsAsync(new StorageObjectKey(key), CancellationToken.None));
        using (var gone = await s3.SendAsync(new HttpRequestMessage(HttpMethod.Head,
                   S3Presigner.Presign(options, credential, HttpMethod.Head, new StorageObjectKey(key), null,
                       signedAt.AddMinutes(5), signedAt))))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        using var refusedRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/agent/replica-deletions/{replicaId}/storage/access");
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
