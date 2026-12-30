using BackupPlatform.Api.Downloads;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static BackupPlatform.UnitTests.RestoreFixtures;

namespace BackupPlatform.UnitTests;

public sealed class SoundCopyTableTests
{
    private static readonly AgentId Agent = AgentId.New();

    private static RestoreSource Source(Func<RestoreSource, RestoreSource>? mutate = null)
    {
        var source = new RestoreSource(BackupTypes.Full, "{}", BackupReplicaStatus.Available, null,
            "Verified", Now.AddDays(-1), "sha256", 64, BackupStorageExecutionLocation.Backend,
            null, "central", "default", Guid.NewGuid(), Hash, 1000, Hash, 1000, "sha256");
        return mutate?.Invoke(source) ?? source;
    }

    [Theory]
    [InlineData("available-verified", true)]
    [InlineData("delete-pending-in-grace", true)]
    [InlineData("delete-pending-past-grace", false)]
    [InlineData("deleting", false)]
    [InlineData("delete-failed", false)]
    [InlineData("deleted", false)]
    [InlineData("quarantined", false)]
    [InlineData("unverified", false)]
    [InlineData("verified-without-timestamp", false)]
    [InlineData("wrong-checksum-algorithm", false)]
    [InlineData("short-checksum", false)]
    [InlineData("checksum-mismatch", false)]
    [InlineData("size-mismatch", false)]
    [InlineData("artifact-algorithm-mismatch", false)]
    public void EveryReaderGivesTheSameVerdictForRestoreSource(string variant, bool expected)
    {
        var source = variant switch
        {
            "available-verified" => Source(),
            "delete-pending-in-grace" => Source(s => s with { Status = BackupReplicaStatus.DeletePending, DeleteAfter = Now.AddHours(1) }),
            "delete-pending-past-grace" => Source(s => s with { Status = BackupReplicaStatus.DeletePending, DeleteAfter = Now.AddHours(-1) }),
            "deleting" => Source(s => s with { Status = BackupReplicaStatus.Deleting }),
            "delete-failed" => Source(s => s with { Status = BackupReplicaStatus.DeleteFailed }),
            "deleted" => Source(s => s with { Status = BackupReplicaStatus.Deleted }),
            "quarantined" => Source(s => s with { Status = BackupReplicaStatus.Quarantined }),
            "unverified" => Source(s => s with { VerificationState = "Unverified" }),
            "verified-without-timestamp" => Source(s => s with { VerifiedAt = null }),
            "wrong-checksum-algorithm" => Source(s => s with { ChecksumAlgorithm = "md5" }),
            "short-checksum" => Source(s => s with { ChecksumLength = 63 }),
            "checksum-mismatch" => Source(s => s with { Checksum = new string('c', 64) }),
            "size-mismatch" => Source(s => s with { SizeBytes = 999 }),
            "artifact-algorithm-mismatch" => Source(s => s with { ArtifactChecksumAlgorithm = "md5" }),
            _ => throw new ArgumentOutOfRangeException(nameof(variant))
        };

        Assert.Equal(expected, SoundCopy.IsSound(source, Now));
        Assert.Equal(expected, RestoreSourceEvaluator.Evaluate(source, Agent, Now, allowChainTypes: true).Eligible);
        Assert.Equal(expected, BackupRetrievability.CanBeRestored(source, Agent, jobAgentRevoked: false, directStorage: false, Now));
        Assert.Equal(expected, BackupRetrievability.CanBeDownloaded(source, Agent, jobAgentRevoked: false, Now));
    }

    private static (BackupArtifact Artifact, BackupReplica Replica) FileSource(
        string verification = "Verified", bool omitVerifiedAt = false)
    {
        var tenant = TenantId.New();
        var artifact = new BackupArtifact(Guid.NewGuid(), tenant, Guid.NewGuid(), 1000, Hash, Hash, "sha256",
            Now.AddDays(-1), "{\"engine\":\"file-system\"}", "{}");
        var replica = new BackupReplica(Guid.NewGuid(), tenant, artifact.Id, "central", "default", "tenant/backup.zip",
            1000, Hash, "sha256", verification, "ReadBack", Now.AddDays(-1), omitVerifiedAt ? null : Now.AddDays(-1));
        artifact.AddReplica(replica);
        return (artifact, replica);
    }

    private static DownloadService ServiceFor(BackupArtifact artifact, DateTimeOffset now) =>
        new(new FakeDownloadStore(artifact), new FakeResolver(new FakeProvider()), new FakeAgentSource(),
            new FakeTimeProvider(now), NullLogger<DownloadService>.Instance);
    [Theory]
    [InlineData("available", true)]
    [InlineData("delete-pending-in-grace", true)]
    [InlineData("delete-pending-past-grace", false)]
    [InlineData("unverified", false)]
    public async Task EveryReaderGivesTheSameVerdictForAStoredCopy(string variant, bool expected)
    {
        var (artifact, replica) = FileSource(variant == "unverified" ? "Unverified" : "Verified",
            omitVerifiedAt: variant == "unverified");
        var evalNow = Now;
        if (variant.StartsWith("delete-pending", StringComparison.Ordinal))
        {
            artifact.RequestDelete(Now, null);
            evalNow = variant == "delete-pending-in-grace" ? Now : replica.DeleteAfter!.Value;
        }

        Assert.Equal(expected, SoundCopy.IsSound(RestoreSource.From(artifact, replica), evalNow));
        Assert.Equal(expected, RestoreSourceEvaluator.Evaluate(artifact, replica, Agent, evalNow).Eligible);
        Assert.Equal(expected, BackupRetrievability.CanBeRestored(RestoreSource.From(artifact, replica), Agent, false, false, evalNow));
        Assert.Equal(expected, BackupRetrievability.CanBeDownloaded(RestoreSource.From(artifact, replica), Agent, false, evalNow));

        var availability = await ServiceFor(artifact, evalNow).GetAvailabilityAsync(artifact.TenantId, artifact.Id, default);
        Assert.Equal(expected, availability!.Available);

        var resolved = await Record.ExceptionAsync(() => BackupArchiveAccess.ResolveAsync(
            artifact.TenantId, artifact.Id, new FakeDownloadStore(artifact), new FakeResolver(new FakeProvider()), null, evalNow, default));
        Assert.Equal(expected, resolved is null);
        if (resolved is BackupArchiveException exception) Assert.Equal("replica_unavailable", exception.Code);
        Assert.True(resolved is null or BackupArchiveException);
    }

    [Fact]
    public async Task AnOpenDownloadKeepsItsPinnedCopyAfterTheGraceTimeEnds()
    {
        var (artifact, replica) = FileSource();
        var session = new DownloadSession(Guid.NewGuid(), artifact, replica, Guid.NewGuid(), "backup.zip", Now, TimeSpan.FromDays(3));
        artifact.RequestDelete(Now, null);
        var evalNow = replica.DeleteAfter!.Value.AddHours(1);
        Assert.False(SoundCopy.IsSound(RestoreSource.From(artifact, replica), evalNow));

        var (stream, pinned) = await ServiceFor(artifact, evalNow).OpenReadWithFallbackAsync(session, default, verifyFull: false);

        Assert.Equal(session.Id, pinned.Id);
        Assert.Equal(replica.Id, pinned.ReplicaId);
        await using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(replica.Id, session.ReplicaId);
    }

    [Fact]
    public async Task ANewDownloadPastTheGraceTimeIsRefused()
    {
        var (artifact, replica) = FileSource();
        artifact.RequestDelete(Now, null);
        var evalNow = replica.DeleteAfter!.Value.AddHours(1);

        var availability = await ServiceFor(artifact, evalNow).GetAvailabilityAsync(artifact.TenantId, artifact.Id, default);
        Assert.False(availability!.Available);
        Assert.Throws<ArgumentException>(() => new DownloadSession(Guid.NewGuid(), artifact, replica, Guid.NewGuid(), "backup.zip", evalNow, TimeSpan.FromHours(1)));
    }

    private sealed class FakeDownloadStore(BackupArtifact artifact) : IDownloadStore
    {
        public Task<BackupArtifact?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
            Task.FromResult<BackupArtifact?>(artifact);

        public Task<DownloadSession?> CreateAsync(DownloadCreateCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DownloadSession?> GetAsync(TenantId tenantId, Guid sessionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DownloadSession?> TransitionAsync(Guid sessionId, DownloadTransition transition, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DownloadSession?> ExpireSessionAsync(TenantId tenantId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DownloadSession?> SwitchReplicaAsync(Guid sessionId, Guid currentReplicaId, string? expectedOwner, BackupReplica newReplica, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RecordRefusalAsync(DownloadRefusalCommand command, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> IsShareRevokedAsync(TenantId tenantId, Guid shareId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<string?> GetJobNameAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) => Task.FromResult<string?>("job");
    }

    private sealed class FakeResolver(IStorageProvider provider) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) => provider;
        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private sealed class FakeProvider : IStorageProvider
    {
        public StorageProviderId Id => new("central");
        public StorageTopology Topology => StorageTopology.BackendRelayed;
        public StorageCapabilities Capabilities => new([StorageCapabilityIds.Read]);

        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream([1, 2, 3]));
        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) => throw new NotSupportedException();
        public async IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class FakeAgentSource : IAgentDownloadSource
    {
        public Task<string?> GetUnavailableReasonAsync(TenantId tenantId, BackupReplica replica, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<Stream> OpenReadAsync(DownloadSession session, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ReleaseAsync(Guid sessionId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
