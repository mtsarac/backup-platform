using BackupPlatform.Contracts.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Local;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

internal sealed record SeededWorld(StoreAgent Agent, BackupJob Job, SeededBackup Backup);

internal sealed class RetentionServiceWorld : IDisposable
{
    public static readonly DateTimeOffset Accepted = new(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

    private const int MaxStoreConnections = 16;
    private readonly List<string> _directories = [];

    private RetentionServiceWorld(BackupStoreHarness harness)
    {
        Harness = harness;
        Root = NewDirectory();
        Local = new LocalStorageProvider(new LocalStorageOptions(Root));
        Storage = new CountingStorage(Local);
        Resolver = new TestStorageResolver();
        Resolver.Add(StorageProviderId.Local, "local", null, Storage);
        Resolver.Add(StorageProviderId.Central, "local", null, Storage);
    }

    public BackupStoreHarness Harness { get; }
    public string Root { get; }
    public LocalStorageProvider Local { get; }
    public CountingStorage Storage { get; }
    public TestStorageResolver Resolver { get; }

    public static Task RunAsync(Func<RetentionServiceWorld, Task> test) => BackupStoreHarness.WithIsolatedDatabaseAsync(async harness =>
    {
        using var world = new RetentionServiceWorld(harness);
        await test(world);
    });

    public DbContextOptions<PlatformDbContext> DbOptions() => new DbContextOptionsBuilder<PlatformDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(Harness.Database.ConnectionString) { MaxPoolSize = MaxStoreConnections }.ConnectionString).Options;

    public RetentionStoreFacade Store(BackupRetentionOptions? options = null) => new(DbOptions(), options);

    public BackupRetentionService Service(string node, TimeProvider clock, IBackupRetentionPlatformStore? store = null, BackupRetentionOptions? options = null) =>
        new(store ?? Store(options), Resolver, options ?? new BackupRetentionOptions(), new BackupNodeIdentity(node), clock, new OpenWorkspaceGate(), NullLogger<BackupRetentionService>.Instance);

    public BackupStorageSweeper Sweeper(TimeProvider clock, BackupRetentionOptions? options = null) =>
        new(Store(), Resolver, options ?? new BackupRetentionOptions(), clock, NullLogger<BackupStorageSweeper>.Instance);

    public BackupArtifactService Artifacts(TimeProvider clock, BackupRetentionOptions? options = null) =>
        new(Store(), new ScheduleStoreFacade(DbOptions(), AdmitAllBackupAdmission.Instance), options ?? new BackupRetentionOptions(), clock);

    public static void SetClock(MutableClock clock, DateTimeOffset at) => clock.Advance(at - clock.GetUtcNow());


    public async Task<SeededWorld> SeedAsync(BackupRetentionPolicy? policy = null, DateTimeOffset? acceptedAt = null, bool writeFile = true, bool withNewer = false)
    {
        var agent = await Harness.AddAgentAsync();
        var job = await RetentionKit.AddJobAsync(Harness, agent, policy);
        var backup = await RetentionKit.SeedAsync(Harness, agent, job, acceptedAt ?? Accepted);
        if (writeFile) Place(backup.Key);
        if (withNewer)
        {
            var newer = await RetentionKit.SeedAsync(Harness, agent, job, (acceptedAt ?? Accepted).AddSeconds(1));
            Place(newer.Key);
        }
        return new SeededWorld(agent, job, backup);
    }

    public async Task<SeededBackup> SeedMoreAsync(SeededWorld world, DateTimeOffset acceptedAt, bool writeFile = true)
    {
        var backup = await RetentionKit.SeedAsync(Harness, world.Agent, world.Job, acceptedAt);
        if (writeFile) Place(backup.Key);
        return backup;
    }

    public async Task<SeededAttempt> SeedFailedAttemptAsync(StoreAgent agent, string code, DateTimeOffset at)
    {
        var job = await RetentionKit.AddJobAsync(Harness, agent);
        var store = Harness.Store();
        var run = await Harness.StartRunAsync(store, job, Guid.NewGuid().ToString("N"), at);
        var claim = await BackupStoreHarness.ClaimAsync(store, agent, at.AddSeconds(1)) ?? throw new InvalidOperationException("The agent could not claim the run.");
        await BackupStoreHarness.StartAttemptAsync(store, claim, at.AddSeconds(2));
        await BackupStoreHarness.CompleteAsync(store, claim, BackupStoreHarness.Failed(code), at.AddSeconds(3));
        return new SeededAttempt(agent.TenantId, job.Id, run.Id, claim.Attempt.Id);
    }


    public string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp_retention_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        _directories.Add(path);
        return path;
    }

    public string PathOf(string key, string? root = null) => Path.Combine(root ?? Root, key.Replace('/', Path.DirectorySeparatorChar));

    public string Place(string key, string? root = null, DateTimeOffset? modified = null, byte[]? content = null)
    {
        var path = PathOf(key, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? [1, 2, 3, 4]);
        if (modified is { } at) File.SetLastWriteTimeUtc(path, at.UtcDateTime);
        return path;
    }

    public bool Exists(string key, string? root = null) => File.Exists(PathOf(key, root));

    public void Backdate(string key, DateTimeOffset modified, string? root = null) => File.SetLastWriteTimeUtc(PathOf(key, root), modified.UtcDateTime);


    public async Task<BackupReplica> ReplicaAsync(Guid replicaId)
    {
        await using var context = Harness.Database.CreatePlatformContext();
        return await context.BackupReplicas.AsNoTracking().SingleAsync(replica => replica.Id == replicaId);
    }

    public async Task<BackupArtifact> ArtifactAsync(Guid artifactId)
    {
        await using var context = Harness.Database.CreatePlatformContext();
        return await context.BackupArtifacts.AsNoTracking().Include(artifact => artifact.Replicas).SingleAsync(artifact => artifact.Id == artifactId);
    }

    public void Dispose()
    {
        foreach (var path in Enumerable.Reverse(_directories))
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

internal sealed record SeededAttempt(TenantId TenantId, Guid JobId, Guid RunId, Guid AttemptId)
{
    public string Key(string name = RetentionKit.ManagedFileName, string? prefix = null) =>
        (prefix is null ? "" : prefix + "/") + $"{BackupPlatform.Contracts.Backups.ManagedBackupLayout.AttemptScope(TenantId.Value, JobId, RunId, AttemptId)}/{name}";
}

internal sealed class TestStorageResolver : IBackupStorageResolver
{
    private readonly List<(StorageProviderId Provider, string Target, TenantId? Scope, IStorageProvider Storage, string Name)> _entries = [];

    public void Add(StorageProviderId provider, string target, TenantId? scope, IStorageProvider storage, string? name = null) =>
        _entries.Add((provider, target, scope, storage, name ?? $"{provider.Value}:{target}"));

    public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
        _entries.FirstOrDefault(entry => entry.Provider.Value == storageProvider && entry.Target == storageTarget && (entry.Scope is null || entry.Scope == tenantId)).Storage;

    public IReadOnlyList<BackupManagedStorage> ManagedStorages =>
        [.. _entries.Select(entry => new BackupManagedStorage(entry.Name, entry.Provider, entry.Scope, entry.Storage))];
}

internal sealed class CountingStorage(IStorageProvider inner) : IStorageProvider
{
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _deleteCalls = [];
    private readonly Dictionary<string, int> _deletions = [];
    private readonly Queue<Exception> _faults = new();

    public Action<string>? AfterDelete { get; set; }

    public void FailNextDelete(Exception fault)
    {
        lock (_gate) _faults.Enqueue(fault);
    }

    public int DeleteCalls(string key)
    {
        lock (_gate) return _deleteCalls.GetValueOrDefault(key);
    }

    public int Deletions(string key)
    {
        lock (_gate) return _deletions.GetValueOrDefault(key);
    }

    public int TotalDeleteCalls
    {
        get
        {
            lock (_gate) return _deleteCalls.Values.Sum();
        }
    }

    public StorageProviderId Id => inner.Id;
    public StorageTopology Topology => inner.Topology;
    public StorageCapabilities Capabilities => inner.Capabilities;

    public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken cancellationToken) =>
        inner.PutAsync(key, content, options, progress, cancellationToken);

    public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) => inner.ExistsAsync(key, cancellationToken);

    public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken) => inner.GetMetadataAsync(key, cancellationToken);

    public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) => inner.OpenReadAsync(key, cancellationToken);

    public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken) =>
        inner.VerifyAsync(key, expected, cancellationToken);

    public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) => inner.AbortTransferAsync(key, providerState, cancellationToken);
    public async Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        Exception? fault = null;
        lock (_gate)
        {
            _deleteCalls[key.Value] = _deleteCalls.GetValueOrDefault(key.Value) + 1;
            if (_faults.Count > 0) fault = _faults.Dequeue();
        }

        if (fault is not null) throw fault;
        var existed = await inner.DeleteAsync(key, cancellationToken);
        if (existed)
        {
            lock (_gate) _deletions[key.Value] = _deletions.GetValueOrDefault(key.Value) + 1;
        }

        AfterDelete?.Invoke(key.Value);
        return existed;
    }

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
        inner.EnumerateAsync(prefix, modifiedBefore, cancellationToken);
}

internal sealed class FlakyRetentionStore(IBackupRetentionPlatformStore inner) : IBackupRetentionPlatformStore
{
    private int _completeFailures;

    public int CompleteCalls { get; private set; }

    public void FailNextCompletions(int count) => _completeFailures = count;

    public Task<BackupRetentionApplication> ApplyExpiredRetentionAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken, Guid? afterJobId = null) =>
        inner.ApplyExpiredRetentionAsync(now, limit, cancellationToken, afterJobId);

    public Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimDueDeletionsAsync(string owner, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken cancellationToken) =>
        inner.ClaimDueDeletionsAsync(owner, now, lease, limit, cancellationToken);

    public Task<TimeSpan?> RemainingDeletionLeaseAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken) =>
        inner.RemainingDeletionLeaseAsync(replicaId, leaseToken, now, cancellationToken);

    public Task<bool> CompleteDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        CompleteCalls++;
        if (_completeFailures > 0)
        {
            _completeFailures--;
            throw new InvalidOperationException("The database connection was lost.");
        }

        return inner.CompleteDeletionAsync(replicaId, leaseToken, now, cancellationToken);
    }

    public Task<bool> FailDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, string failureCode, DateTimeOffset? nextAttemptAt, CancellationToken cancellationToken) =>
        inner.FailDeletionAsync(replicaId, leaseToken, now, failureCode, nextAttemptAt, cancellationToken);

    public Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        inner.GetArtifactAsync(tenantId, artifactId, cancellationToken);

    public Task<IReadOnlySet<string>> FindReferencedKeysAsync(string storageProvider, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) =>
        inner.FindReferencedKeysAsync(storageProvider, keys, cancellationToken);

    public Task<IReadOnlyDictionary<Guid, BackupAttemptActivity>> GetAttemptActivityAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken) =>
        inner.GetAttemptActivityAsync(attemptIds, cancellationToken);

    public Task<ClaimedStorageCleanup?> BeginSweptDeletionAsync(string storageProvider, string storageName, TenantId? storageScope, ManagedStorageKey key, string objectKey, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
        inner.BeginSweptDeletionAsync(storageProvider, storageName, storageScope, key, objectKey, now, leaseDuration, cancellationToken);

    public Task<IReadOnlyList<PendingStorageCleanup>> ListPendingSweptDeletionsAsync(string storageProvider, string storageName, TenantId? storageScope, DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        inner.ListPendingSweptDeletionsAsync(storageProvider, storageName, storageScope, now, limit, cancellationToken);

    public Task<ClaimedStorageCleanup?> ClaimPendingSweptDeletionAsync(Guid cleanupId, TenantId? storageScope, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
        inner.ClaimPendingSweptDeletionAsync(cleanupId, storageScope, now, leaseDuration, cancellationToken);

    public Task<bool> CompleteSweptDeletionAsync(Guid cleanupId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken) =>
        inner.CompleteSweptDeletionAsync(cleanupId, leaseToken, now, cancellationToken);
    public Task<int> PruneScheduleOccurrencesAsync(DateTimeOffset decidedBefore, int limit, CancellationToken cancellationToken) =>
        inner.PruneScheduleOccurrencesAsync(decidedBefore, limit, cancellationToken);
}

internal sealed class OpenWorkspaceGate : IWorkspaceOperationGate
{
    public bool IsFenced(Guid workspaceId) => false;

    public Task<IWorkspaceOperationLease?> TryEnterAsync(TenantId workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IWorkspaceOperationLease?>(new Lease());

    public Task<WorkspaceFenceOutcome> AcquireAsync(TenantId workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult(WorkspaceFenceOutcome.Acquired);

    public Task ReleaseAsync(TenantId workspaceId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EnableMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DisableMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IWorkspaceMountAccessLease?> TryEnterMountAccessAsync(TenantId workspaceId, CancellationToken cancellationToken) =>
        Task.FromResult<IWorkspaceMountAccessLease?>(null);

    private sealed class Lease : IWorkspaceOperationLease
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
