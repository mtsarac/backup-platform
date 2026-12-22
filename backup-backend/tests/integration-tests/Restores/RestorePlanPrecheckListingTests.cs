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

public sealed class RestorePlanPrecheckListingTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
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
    public async Task A_valid_plan_prechecks_and_an_unchanged_confirm_keeps_the_same_record()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "precheck-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "precheck-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        var now = T0.AddHours(3);
        var service = Service(agent.TenantId, now);
        var target = T0.AddMinutes(5);
        var prechecked = await service.PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);

        Assert.Equal(RestorePlanCheckOutcome.Valid, prechecked.Outcome);
        Assert.NotNull(prechecked.PrecheckId);
        Assert.Equal(target, prechecked.RequestedAt);
        Assert.Equal(target, prechecked.EffectiveAt);
        Assert.Equal([BackupTypes.Full, BackupTypes.TransactionLog], prechecked.Parts.Select(part => part.BackupType));

        var confirmed = await service.PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target, PrecheckId: prechecked.PrecheckId), default);

        Assert.Equal(RestorePlanCheckOutcome.Valid, confirmed.Outcome);
        Assert.Equal(prechecked.PrecheckId, confirmed.PrecheckId);
        Assert.False(confirmed.RequiresConfirmation);
    }

    [Fact]
    public async Task A_newer_log_invalidates_the_plan_and_returns_a_fresh_precheck()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "newer-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var firstLogAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "newer-log-one", firstLogAt, Chain(firstLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));

        var now = T0.AddHours(3);
        var service = Service(agent.TenantId, now);
        var target = T0.AddMinutes(5);
        var prechecked = await service.PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, prechecked.Outcome);

        var secondLogAt = T0.AddMinutes(20);
        await CompleteLogAsync(store, agent, job, "newer-log-two", secondLogAt, Chain(secondLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 20, last: ExactLsn + 30));

        var confirmed = await service.PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target, PrecheckId: prechecked.PrecheckId), default);

        Assert.Equal(RestorePlanCheckOutcome.Changed, confirmed.Outcome);
        Assert.Equal(RestorePlanReasons.NewerLog, confirmed.Reason);
        Assert.True(confirmed.RequiresConfirmation);
        Assert.NotEqual(prechecked.PrecheckId, confirmed.PrecheckId);
        var tenant = new MutableTenantContext(agent.TenantId);
        var precheckStore = new PostgreSqlRestorePlanPrecheckStore(fixture.Options, tenant);
        Assert.True((await precheckStore.GetAsync(agent.TenantId, prechecked.PrecheckId!.Value, default))!.IsSuperseded);
        await using var context = fixture.CreatePlatformContext();
        Assert.False(context.RestoreOperations.Any(operation => operation.TenantId == agent.TenantId));
    }

    [Fact]
    public async Task The_precheck_is_tenant_scoped_and_a_cross_tenant_job_or_precheck_is_denied()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "tenant-precheck-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));

        var now = T0.AddHours(3);
        var own = Service(agent.TenantId, now);
        var prechecked = await own.PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: T0.AddMinutes(1)), default);
        var otherTenant = TenantId.New();
        var other = Service(otherTenant, now);

        await Assert.ThrowsAsync<JobNotFoundException>(() => other.PrecheckAsync(otherTenant, job.Id, new RestorePlanPrecheckRequest(At: T0.AddMinutes(1)), default));
        Assert.Null(await new PostgreSqlRestorePlanPrecheckStore(fixture.Options, new MutableTenantContext(otherTenant)).GetAsync(otherTenant, prechecked.PrecheckId!.Value, default));
    }

    private RestorePlanPrecheckService Service(TenantId tenantId, DateTimeOffset now) =>
        new(new PostgreSqlRestorePlanPrecheckStore(fixture.Options, new MutableTenantContext(tenantId)), new FixedTime(now));

    private static async Task CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain), at.AddMinutes(1));
    }

    private static async Task CompleteLogAsync(RunStoreFacade store, StoreAgent agent, BackupJob job, string key, DateTimeOffset at, WireChain chain)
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
        var plan = new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.TransactionLog, Schedule()) };
        await using (var context = fixture.CreatePlatformContext())
        {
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
