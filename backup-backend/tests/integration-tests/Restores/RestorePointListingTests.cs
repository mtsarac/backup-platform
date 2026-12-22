using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Restores;
using Completion = BackupPlatform.Application.Backups.BackupCompletion;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;

namespace BackupPlatform.IntegrationTests;

public sealed class RestorePointListingTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly decimal ExactLsn = 123456789012345678901234m;
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task The_listing_api_and_the_job_detail_window_come_from_the_same_resolver_output()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "shared-full", T0);
        var differentialAt = T0.AddHours(1);
        await CompleteDifferentialAsync(store, agent, job, "shared-differential", differentialAt,
            Chain(differentialAt.AddMinutes(1), type: BackupTypes.Differential));
        var logAt = T0.AddHours(2);
        await CompleteLogAsync(store, agent, job, "shared-log", logAt,
            Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        var now = T0.AddHours(3);
        var tenant = new MutableTenantContext(agent.TenantId);
        var service = new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, tenant), new FixedTime(now));
        var listing = await service.ListAsync(agent.TenantId, new RestorePointQuery(job.Id, T0.AddMinutes(-1), now, logAt.AddMinutes(1)), default);
        var detail = await new PostgreSqlBackupUiStore(fixture.Options, tenant).GetJobAsync(agent.TenantId, job.Id, now, default);

        var path = Assert.Single(listing.Paths);
        Assert.Equal("Database", path.DatabaseName);
        Assert.Equal(RestorePointPathKind.LogBacked, path.Kind);
        Assert.Equal(T0.AddMinutes(1), path.EarliestAt);
        Assert.Equal(logAt.AddMinutes(1), path.LatestAt);
        Assert.NotNull(listing.Target);
        Assert.True(listing.Target!.IsCovered);
        Assert.Equal([BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog],
            listing.Target.Members.Select(member => member.BackupType));
        Assert.NotNull(detail);
        Assert.NotNull(detail!.RestorableWindow);
        Assert.Equal(path.EarliestAt, detail.RestorableWindow!.EarliestAt);
        Assert.Equal(path.LatestAt, detail.RestorableWindow.LatestAt);
    }

    [Fact]
    public async Task Restore_points_are_tenant_scoped_and_another_tenants_context_reads_none()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "tenant-full", T0);

        var other = TenantId.New();
        var otherStore = new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(other));
        Assert.False(await otherStore.ExistsAsync(other, job.Id, default));
        Assert.Empty(await otherStore.ListMembersAsync(other, job.Id, T0.AddDays(-1), T0.AddDays(1), T0.AddHours(1), default));
        var service = new RestorePointService(otherStore, new FixedTime(T0.AddHours(1)));
        await Assert.ThrowsAsync<JobNotFoundException>(() => service.ListAsync(other, new RestorePointQuery(job.Id, T0.AddDays(-1), T0.AddDays(1)), default));
    }

    private static async Task CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain? chain = null)
    {
        await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain ?? Chain(at.AddMinutes(1))), at.AddMinutes(1));
    }

    private static async Task CompleteDifferentialAsync(RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.Differential);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));
    }

    private static async Task CompleteLogAsync(RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.TransactionLog);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));
    }

    private async Task<BackupJob> AddChainJobAsync(BackupStoreHarness harness, StoreAgent agent)
    {
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        var configuration = new BackupConfiguration(DatabaseEngines.MsSql, "Database", "localhost", null, true, null,
            true, false, "default", "", false, "Preferred", "Preferred")
        { Destinations = [new BackupDestination("local", connection.Id, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }] };
        BackupSchedule Schedule() => BackupSchedule.Create(true, "0 * * * *", "UTC", null, T0);
        var plan = new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.Differential, Schedule()), BackupPlanEntry.Create(BackupTypes.TransactionLog, Schedule()) };
        await using (var context = fixture.CreatePlatformContext())
        {
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.differential", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.log", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            await context.SaveChangesAsync();
        }

        return (await harness.Store().CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, "Chain job", agent.AgentId, configuration, T0, plan: plan), default))!;
    }

    private static Completion Success(DateTimeOffset at, WireChain chain) =>
        new("Succeeded", null, new BackupArtifactResult(100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", at,
            "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)],
            ChainMetadata: chain));

    private static WireChain Chain(DateTimeOffset at, string type = BackupTypes.Full, decimal? first = null, decimal? last = null) => new()
    {
        BackupType = type,
        FirstLsn = first ?? ExactLsn,
        LastLsn = last ?? ExactLsn + 10,
        AnchorBaseLsn = ExactLsn - 1,
        DifferentialBaseLsn = type == BackupTypes.Differential ? ExactLsn : ExactLsn - 2,
        DatabaseFamilyId = Family,
        RecoveryForkId = Fork,
        ForkPointLsn = ExactLsn - 3,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        RecoveryModel = "Full",
        HasBulkLoggedData = false,
        IsCopyOnly = false,
        DatabaseName = "Database"
    };
}
