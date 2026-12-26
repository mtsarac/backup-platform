using BackupPlatform.Application.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.IntegrationTests.Storage.Connections;

public sealed class StorageConnectionAutoTestIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly StorageConnectionTestOptions Settings = new()
    {
        Interval = TimeSpan.FromHours(1),
        RetryDelay = TimeSpan.FromMinutes(5),
        Timeout = TimeSpan.FromMinutes(1)
    };

    private readonly ConnectionWorld _world = new(fixture);
    private readonly MutableClock _clock = new(Start);
    private readonly string _root = Directory.CreateTempSubdirectory("central-auto-test-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class RootedResolver : IBackupStorageResolver
    {
        public string? Root { get; set; }

        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            Root is null ? null : new CentralStorageProvider(new CentralStorageOptions(Root, tenantId.Value.ToString("N")));

        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }

    private StorageConnectionService Service(RootedResolver resolver)
    {
        var store = _world.Store();
        return new StorageConnectionService(
            store, store, VaultProvider.Catalog(), _world.Secrets(), [new CentralConnectionTester(resolver)], _clock,
            NullLogger<StorageConnectionService>.Instance, new AllowAllLocalAgents());
    }

    [Fact]
    public async Task SetupRunsARealProbeThenAFailureIsRetriedAndARecoveryRecordsANewerTime()
    {
        var tenantId = await _world.TenantAsync();
        var central = await _world.CentralAsync(tenantId);
        var seeded = Path.Combine(_root, "tenant-backup-1.bin");
        await File.WriteAllTextAsync(seeded, "unrelated tenant data");
        var resolver = new RootedResolver { Root = _root };
        var service = Service(resolver);

        var setup = await service.TestAsync(StorageScope.Automated, central.Id, UserId.System, default);

        Assert.Equal(StorageConnectionOutcome.Changed, setup.Outcome);
        Assert.Equal(StorageTestStatus.Succeeded, setup.Value!.Test.Status);
        Assert.Equal("unrelated tenant data", await File.ReadAllTextAsync(seeded));
        Assert.Equal([seeded], Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));

        resolver.Root = Path.Combine(_root, "gone");
        _clock.Advance(TimeSpan.FromMinutes(5));
        var failed = await service.TestAsync(StorageScope.Automated, central.Id, UserId.System, default);

        Assert.Equal(StorageTestStatus.Failed, failed.Value!.Test.Status);
        Assert.Equal("unrelated tenant data", await File.ReadAllTextAsync(seeded));
        Assert.Equal([seeded], Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));

        resolver.Root = _root;
        _clock.Advance(TimeSpan.FromMinutes(5));
        var recovered = await service.TestAsync(StorageScope.Automated, central.Id, UserId.System, default);

        Assert.Equal(StorageTestStatus.Succeeded, recovered.Value!.Test.Status);
        Assert.True(recovered.Value.Test.TestedAt > failed.Value.Test.TestedAt);
        Assert.Equal([seeded], Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
        Assert.Equal(StorageTestStatus.Succeeded, (await _world.RowAsync(central.Id)).LastTestStatus);
        Assert.All(await _world.AuditOfTenantAsync(tenantId), audit => Assert.Equal(AuditActorKind.System, audit.ActorKind));
    }

    [Fact]
    public async Task TheSweepTestsAFreshConnectionOnSetupAndFollowsTheRetryAndPeriodicSchedule()
    {
        var tenantId = await _world.TenantAsync();
        var central = await _world.CentralAsync(tenantId);
        var resolver = new RootedResolver { Root = _root };
        var service = Service(resolver);
        var services = new ServiceCollection();
        services.AddSingleton(_world.Quota.Options());
        services.AddScoped(_ => service);
        using var provider = services.BuildServiceProvider();
        var worker = new StorageConnectionTestWorker(provider.GetRequiredService<IServiceScopeFactory>(), _world.Quota.Options(), Settings, resolver, _clock,
            NullLogger<StorageConnectionTestWorker>.Instance);

        Assert.True(await worker.RunSweepAsync(default) >= 1);
        var setup = await _world.RowAsync(central.Id);
        Assert.Equal(StorageTestStatus.Succeeded, setup.LastTestStatus);
        var setupAt = setup.LastTestedAt;

        await worker.RunSweepAsync(default);
        Assert.Equal(setupAt, (await _world.RowAsync(central.Id)).LastTestedAt);

        resolver.Root = Path.Combine(_root, "gone");
        _clock.Advance(Settings.Interval);
        await worker.RunSweepAsync(default);
        var failed = await _world.RowAsync(central.Id);
        Assert.Equal(StorageTestStatus.Failed, failed.LastTestStatus);
        Assert.True(failed.LastTestedAt > setupAt);

        resolver.Root = _root;
        _clock.Advance(Settings.RetryDelay);
        await worker.RunSweepAsync(default);
        var recovered = await _world.RowAsync(central.Id);
        Assert.Equal(StorageTestStatus.Succeeded, recovered.LastTestStatus);
        Assert.True(recovered.LastTestedAt > failed.LastTestedAt);
    }

    [Fact]
    public async Task ACapacityReadingAloneDoesNotMarkTheConnectionTested()
    {
        var tenantId = await _world.TenantAsync();
        var central = await _world.CentralAsync(tenantId);
        var snapshots = new RecordingSnapshotStore();
        var probe = new StorageCapacityProbeService(_world.Store(), snapshots, new UnusedTaskQueue(), platformStorage: new FixedCapacityClient(), timeProvider: _clock);

        var response = await probe.ProbeAsync(tenantId, central.Id, default);

        Assert.NotNull(response);
        Assert.Single(snapshots.Saved);
        Assert.Null((await _world.RowAsync(central.Id)).LastTestStatus);
    }

    private sealed class FixedCapacityClient : IPlatformStorageCapacityClient
    {
        public Task<(long? TotalBytes, long? UsedBytes, long? FreeBytes)> QueryCapacityAsync(StorageConnection connection, CancellationToken cancellationToken) =>
            Task.FromResult<(long?, long?, long?)>((100, 40, 60));
    }

    private sealed class RecordingSnapshotStore : IStorageCapacitySnapshotStore
    {
        public List<StorageCapacitySnapshot> Saved { get; } = [];

        public Task<StorageCapacitySnapshot?> GetLatestAsync(TenantId tenantId, Guid connectionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<StorageCapacitySnapshot>> GetHistoryAsync(TenantId tenantId, Guid connectionId, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAsync(StorageCapacitySnapshot snapshot, CancellationToken cancellationToken)
        {
            Saved.Add(snapshot);
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedTaskQueue : IStorageCapacityTaskQueue
    {
        public Task<bool> CanUseSnapshotAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StorageCapacityResponse> EnqueueAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StorageCapacityResponse?> GetPendingAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StorageCapacityResponse?> RefreshPendingAsync(TenantId tenantId, Guid connectionId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BackupPlatform.Contracts.Storage.CapacityProbeTaskRequest?> ClaimAsync(BackupPlatform.Application.Agents.AgentIdentity identity, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> IsLiveAsync(BackupPlatform.Application.Agents.AgentIdentity identity, Guid taskId, Guid token, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BackupPlatform.Application.Backups.BackupMutationResult> CompleteAsync(BackupPlatform.Application.Agents.AgentIdentity identity, Guid taskId, BackupPlatform.Contracts.Storage.CapacityProbeCompletionRequest request, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
