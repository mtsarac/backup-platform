extern alias AgentCore;
extern alias AgentTransport;

using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using AgentCore::BackupPlatform.Agent.Core.Connectivity;
using AgentCore::BackupPlatform.Agent.Core.Identity;
using AgentTransport::BackupPlatform.Agent.Transport;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace BackupPlatform.IntegrationTests.Storage;

public sealed class CentralDownloadEndpointTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private sealed class TenantCentral(string root) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == "central" ? new CentralStorageProvider(new CentralStorageOptions(root, tenantId.Value.ToString("N"))) : null;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed class UnboundStorage : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) => null;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed class StaticCredentialStore(AgentLocalIdentity identity) : IAgentCredentialStore
    {
        public Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<AgentLocalIdentity?>(identity);
        public Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Arrangement(RestoreApiScenario scenario, string root, RestoreTask task, string key, byte[] data) : IAsyncDisposable
    {
        public RestoreApiScenario Scenario { get; } = scenario;
        public string Root { get; } = root;
        public RestoreTask Task { get; } = task;
        public string Key { get; } = key;
        public byte[] Data { get; } = data;
        public string PathOfObject => System.IO.Path.Combine(Root, "tenants", Scenario.TenantId.ToString("N"), Key);

        public async ValueTask DisposeAsync()
        {
            await Scenario.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static byte[] Content(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 31 + 7)).ToArray();

    private async Task<Arrangement> ArrangeAsync(bool kestrel = false, bool agentLocal = false, bool bound = true, IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "central-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var scenario = await RestoreApiScenario.CreateAsync(fixture, configuration: configuration, kestrel: kestrel, configureServices: services =>
        {
            services.RemoveAll<IBackupStorageResolver>();
            services.AddSingleton<IBackupStorageResolver>(bound ? new TenantCentral(root) : new UnboundStorage());
        });
        var backup = await scenario.AcceptBackupAsync(agentLocal: agentLocal);
        var data = Content(3 * 1024 * 1024 + 5);
        var checksum = Convert.ToHexStringLower(SHA256.HashData(data));
        await scenario.ExecuteAsync("""
            WITH artifact AS (UPDATE backup_artifacts SET "ArtifactChecksum" = @c, "SizeBytes" = @s WHERE "Id" = @a RETURNING 1)
            UPDATE backup_replicas SET "Checksum" = @c, "SizeBytes" = @s WHERE "ArtifactId" = @a
            """, ("c", checksum), ("s", (long)data.Length), ("a", backup.ArtifactId));
        var path = System.IO.Path.Combine(root, "tenants", scenario.TenantId.ToString("N"), backup.Key);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, data);
        await scenario.StartAsync(backup.ArtifactId);
        var task = await scenario.MustPollRestoreAsync();
        using var started = await scenario.StartAttemptRawAsync(task);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        return new Arrangement(scenario, root, task, backup.Key, data);
    }

    private static HttpRequestMessage Get(Arrangement a, string operation, EnrolledAgent? caller = null, Guid? lease = null, Guid? attempt = null)
    {
        caller ??= a.Scenario.Agent;
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/agent/restore-tasks/{attempt ?? a.Task.AttemptId}/central/{operation}");
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(caller.CredentialId, caller.Secret));
        request.Headers.Add("X-Backup-Agent-Protocol", "1.0");
        request.Headers.Add(TaskStorageProtocol.LeaseHeader, (lease ?? a.Task.LeaseToken).ToString("D"));
        request.Headers.Add(TaskStorageProtocol.RestoreHeader, a.Task.OperationId.ToString("D"));
        request.Headers.Add(TaskStorageProtocol.ArtifactHeader, a.Task.ArtifactId.ToString("D"));
        return request;
    }

    private static string ErrorOf(HttpResponseMessage response) => AgentWorld.ReadJson(response).GetProperty("error").GetString()!;

    [Fact]
    public async Task TheReplicaIsStreamedByteForByteUnderTheRestoreLease()
    {
        await using var a = await ArrangeAsync();

        using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content"), HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(a.Data.Length, response.Content.Headers.ContentLength);
        Assert.Equal(a.Data, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task AFencedWorkspaceRefusesTheRestoreReadWithStorageMoving()
    {
        await using var a = await ArrangeAsync();
        await using (var db = fixture.CreatePlatformContext())
        {
            db.WorkspaceFences.Add(new WorkspaceFence(new TenantId(a.Scenario.TenantId), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var refusal = AgentWorld.ReadJson(response);
        Assert.Equal(WorkspaceFenceRefusal.StorageMoving, refusal.GetProperty("error").GetString());
        Assert.Equal(WorkspaceFenceRefusal.StorageMovingMessage, refusal.GetProperty("message").GetString());
    }

    [Fact]
    public async Task TheMetadataIsTheEvidenceTheServerRecordedAndNothingTheAgentSays()
    {
        await using var a = await ArrangeAsync();

        using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var info = AgentWorld.ReadJson(response);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(a.Data)), info.GetProperty("checksum").GetString());
        Assert.Equal(a.Data.Length, info.GetProperty("sizeBytes").GetInt64());
    }

    [Fact]
    public async Task AnObjectThatNoLongerMatchesTheRecordedDigestNeverCompletesTheResponse()
    {
        await using var a = await ArrangeAsync();
        var tampered = (byte[])a.Data.Clone();
        tampered[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(a.PathOfObject, tampered);

        byte[]? received = null;
        var failure = await Record.ExceptionAsync(async () =>
        {
            using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content"), HttpCompletionOption.ResponseHeadersRead);
            received = await response.Content.ReadAsByteArrayAsync();
        });

        Assert.True(failure is not null || received!.Length < tampered.Length, "A tampered object must not be delivered in full.");
    }

    [Fact]
    public async Task AnObjectOfAnotherSizeIsRefusedBeforeAnyByteIsSent()
    {
        await using var a = await ArrangeAsync();
        await File.WriteAllBytesAsync(a.PathOfObject, a.Data[..^10]);

        using var content = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content"));
        using var metadata = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));

        Assert.Equal(HttpStatusCode.Conflict, content.StatusCode);
        Assert.Equal("replica_changed", ErrorOf(content));
        Assert.Equal("replica_changed", ErrorOf(metadata));
    }

    [Fact]
    public async Task AMissingObjectIsNotFound()
    {
        await using var a = await ArrangeAsync();
        File.Delete(a.PathOfObject);

        using var content = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content"));
        using var metadata = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));

        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, metadata.StatusCode);
    }

    [Fact]
    public async Task OnlyTheLeaseHolderOfTheRestoreCanReadAndAnotherTenantNever()
    {
        await using var a = await ArrangeAsync();
        var sibling = await a.Scenario.AddAgentAsync();
        var other = await a.Scenario.World.CreateTenantAsync();
        var intruder = await a.Scenario.World.DeclareBackupCapabilityAsync(await a.Scenario.World.EnrollAsync(other));

        using var wrongLease = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content", lease: Guid.NewGuid()));
        using var otherAgent = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content", sibling));
        using var otherTenant = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content", intruder));
        using var unknownAttempt = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content", attempt: Guid.NewGuid()));

        Assert.All(new[] { wrongLease, otherAgent, otherTenant, unknownAttempt }, response =>
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("lease_conflict", ErrorOf(response));
        });
    }

    [Fact]
    public async Task AReplicaThatIsNotCentralIsNotReadableThroughThisRoute()
    {
        await using var a = await ArrangeAsync(agentLocal: true);

        using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "content"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("source_inaccessible", ErrorOf(response));
    }

    [Fact]
    public async Task TheAgentClientReadsTheReplicaOverRealHttp()
    {
        await using var a = await ArrangeAsync(kestrel: true);
        var address = a.Scenario.World.ServerAddress!;
        var identity = new AgentLocalIdentity(a.Scenario.Agent.AgentId, address, Guid.NewGuid(), new AgentStoredCredential(a.Scenario.Agent.CredentialId, a.Scenario.Agent.Secret, 1));
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = address };
        var snapshot = a.Task.Snapshot.Deserialize<RestoreTaskSnapshot>(JsonSerializerOptions.Web)!;
        Assert.Equal("CentralStorage", snapshot.Parts[0].Source.Access);
        var provider = new HttpTaskStorageProviderFactory(http, new AgentBackendEndpoint(address), new StaticCredentialStore(identity)).CreateRestore(snapshot, snapshot.Parts[0]);
        var key = new StorageObjectKey(snapshot.Parts[0].Source.StorageKey);
        var expected = ContentChecksum.Sha256(SHA256.HashData(a.Data));

        var metadata = await provider.GetMetadataAsync(key, CancellationToken.None);
        Assert.Equal(a.Data.Length, metadata!.SizeBytes);
        Assert.Equal(expected, metadata.Checksum);
        Assert.Equal(StorageVerificationStatus.Verified, (await provider.VerifyAsync(key, new StorageVerificationExpectation(a.Data.Length, expected), CancellationToken.None)).Status);
        await using var stream = await provider.OpenReadAsync(key, CancellationToken.None);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        Assert.Equal(a.Data, buffer.ToArray());

        var foreign = await Assert.ThrowsAsync<StorageException>(() => provider.OpenReadAsync(new StorageObjectKey("other/tenant/object.bak"), CancellationToken.None));
        Assert.Equal(StorageFailureKind.AccessDenied, foreign.Kind);
    }

    [Fact]
    public async Task An_unbound_workspace_is_refused_with_storage_unavailable()
    {
        await using var a = await ArrangeAsync(bound: false);

        using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("storage_unavailable", ErrorOf(response));
    }

    [Fact]
    public async Task A_tenant_without_a_central_scope_is_refused_with_scope_not_configured()
    {
        await using var a = await ArrangeAsync(bound: false, configuration: new Dictionary<string, string?> { ["Backups:Storage:Central:AllTenants"] = "false" });

        using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("storage_scope_not_configured", ErrorOf(response));
    }

    [Fact]
    public async Task A_fenced_workspace_refuses_the_central_read_with_storage_moving()
    {
        await using var a = await ArrangeAsync();
        await using (var db = fixture.CreatePlatformContext())
        {
            db.WorkspaceFences.Add(new WorkspaceFence(new TenantId(a.Scenario.TenantId), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        foreach (var operation in new[] { "metadata", "content" })
        {
            using var response = await a.Scenario.World.Anonymous.SendAsync(Get(a, operation));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("storage_moving", ErrorOf(response));
        }

        await using (var db = fixture.CreatePlatformContext())
        {
            db.WorkspaceFences.RemoveRange(db.WorkspaceFences);
            await db.SaveChangesAsync();
        }

        using var restored = await a.Scenario.World.Anonymous.SendAsync(Get(a, "metadata"));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }
}
