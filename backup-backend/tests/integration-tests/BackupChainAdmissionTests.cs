using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Discovery;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.IntegrationTests.Scheduling;
using Microsoft.EntityFrameworkCore;
using Completion = BackupPlatform.Application.Backups.BackupCompletion;
using WireChain = BackupPlatform.Contracts.Backups.BackupChainMetadata;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupChainAdmissionTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = BackupStoreHarness.T0;
    private static readonly decimal Lsn = 123456789012345678901234m;
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Theory]
    [InlineData("master", BackupAdmissionDenialCodes.SystemDatabaseMaster)]
    [InlineData("tempdb", BackupAdmissionDenialCodes.SystemDatabaseTempdb)]
    [InlineData("model", BackupAdmissionDenialCodes.SystemDatabaseModel)]
    public async Task A_system_database_is_refused_at_admission_with_its_own_reason(string database, string code)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddJobAsync(harness, agent, database, copyOnly: false, chain: true);

        var result = await store.StartRunAsync(job.TenantId, job.Id, "system-database", T0, default);

        Assert.Equal((BackupStartOutcome.AdmissionDenied, code), (result.Outcome, result.DenialCode));
        Assert.Empty(await store.ListRunsAsync(job.TenantId, job.Id, 10, default));
    }

    [Fact]
    public async Task A_database_snapshot_is_refused_at_admission()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        await SeedDiscoveryAsync(agent, "SnapshotDb", "database-snapshot");
        var job = await AddJobAsync(harness, agent, "SnapshotDb", copyOnly: false, chain: true);

        var result = await store.StartRunAsync(job.TenantId, job.Id, "snapshot", T0, default);

        Assert.Equal((BackupStartOutcome.AdmissionDenied, BackupAdmissionDenialCodes.DatabaseSnapshot), (result.Outcome, result.DenialCode));
    }

    [Fact]
    public async Task A_second_chain_job_is_refused_and_a_full_only_job_breaks_the_first_chain_as_external()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var chainJob = await AddJobAsync(harness, agent, chain: true, copyOnly: false);
        var rejected = await Assert.ThrowsAsync<InvalidBackupScheduleException>(() => AddJobAsync(harness, agent, chain: true, copyOnly: false));
        Assert.Equal(("plan", "chain_job_exists"), (rejected.Field, rejected.Code));
        var fullOnlyJob = await AddJobAsync(harness, agent);

        await CompleteFullAsync(harness, store, agent, chainJob, "chain-first", T0);
        await CompleteFullAsync(harness, store, agent, fullOnlyJob, "chain-external", T0.AddHours(1));

        await using var context = fixture.CreatePlatformContext();
        var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId && item.JobId == chainJob.Id);
        Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
        Assert.Equal("external-full", chain.BrokenReason);
    }

    [Fact]
    public async Task A_chain_plan_cannot_be_saved_with_copy_only()
    {
        var harness = new BackupStoreHarness(fixture);
        var agent = await harness.AddAgentAsync();
        var rejected = await Assert.ThrowsAsync<InvalidBackupScheduleException>(() => AddJobAsync(harness, agent, chain: true, copyOnly: true));
        Assert.Equal(("copyOnly", "chain_copy_only"), (rejected.Field, rejected.Code));
    }

    [Fact]
    public async Task Typed_enablement_requires_the_anchor_confirmation_and_turns_copy_only_off()
    {
        var kit = new ScheduleKit(fixture);
        var agent = await kit.Runs.AddAgentAsync();
        var job = await kit.AddJobAsync(agent);
        Assert.True(job.Configuration.CopyOnly);
        var service = kit.Service(new MutableClock(T0.AddHours(1)));
        var request = new BackupPlanRequest([
            new BackupPlanEntryRequest(BackupTypes.Full, new BackupScheduleRequest(true)),
            new BackupPlanEntryRequest(BackupTypes.Differential, new BackupScheduleRequest(true))]);

        var rejected = await Assert.ThrowsAsync<InvalidBackupScheduleException>(() => service.ChangePlanAsync(job.TenantId, job.Id, request, default));
        Assert.Equal(("copyOnly", "copy_only_confirmation_required"), (rejected.Field, rejected.Code));
        Assert.True((await kit.JobAsync(job)).Configuration.CopyOnly);

        var changed = await service.ChangePlanAsync(job.TenantId, job.Id, request with { ConfirmNextFullIsAnchor = true }, default);
        var saved = await kit.JobAsync(job);
        Assert.False(saved.Configuration.CopyOnly);
        Assert.True(saved.IsChainEnabled);
        Assert.NotNull(changed);
    }

    [Fact]
    public async Task A_run_is_refused_when_the_agent_does_not_report_the_capability()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddJobAsync(harness, agent);
        await using (var context = fixture.CreatePlatformContext())
        {
            var record = await context.AgentCapabilities.SingleAsync(item => item.AgentId == agent.AgentId && item.Identifier == "mssql.backup.full");
            context.AgentCapabilities.Remove(record);
            await context.SaveChangesAsync();
        }

        var result = await store.StartRunAsync(job.TenantId, job.Id, "capability", T0, default);

        Assert.Equal((BackupStartOutcome.AdmissionDenied, BackupAdmissionDenialCodes.AgentEngineUnsupported), (result.Outcome, result.DenialCode));
    }

    [Fact]
    public async Task A_manual_differential_run_without_a_chain_is_refused_before_a_run_exists()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddJobAsync(harness, agent, chain: true, copyOnly: false);

        var result = await store.StartRunAsync(job.TenantId, job.Id, "typed-no-chain", T0, default, null, BackupTypes.Differential);

        Assert.Equal((BackupStartOutcome.AdmissionDenied, BackupAdmissionDenialCodes.ChainRequired), (result.Outcome, result.DenialCode));
        Assert.Empty(await store.ListRunsAsync(job.TenantId, job.Id, 10, default));
    }

    [Fact]
    public async Task A_manual_differential_run_on_a_broken_chain_is_refused_with_chain_required()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddJobAsync(harness, agent, chain: true, copyOnly: false);
        await CompleteFullAsync(harness, store, agent, job, "anchor", T0);
        await fixture.ExecuteAsync($"UPDATE backup_chains SET \"AdmissionState\" = 'Broken', \"BrokenReason\" = 'log-coverage', \"ClosedAt\" = '2026-10-05T02:00:00Z' WHERE \"TenantId\" = '{agent.TenantId.Value}' AND \"JobId\" = '{job.Id}'");

        var result = await store.StartRunAsync(job.TenantId, job.Id, "broken-chain-diff", T0.AddHours(1), default, null, BackupTypes.Differential);

        Assert.Equal((BackupStartOutcome.AdmissionDenied, BackupAdmissionDenialCodes.ChainRequired), (result.Outcome, result.DenialCode));
    }

    [Fact]
    public async Task An_admitted_differential_run_that_lost_its_anchor_fails_with_a_chain_reason()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddJobAsync(harness, agent, chain: true, copyOnly: false);
        await CompleteFullAsync(harness, store, agent, job, "anchor", T0);

        await using (var context = fixture.CreatePlatformContext())
        {
            context.AgentCapabilities.Add(new AgentCapabilityRecord(agent.AgentId, agent.TenantId, "mssql.backup.differential",
                CapabilitySupport.Supported, null, "fixture", T0));
            await context.SaveChangesAsync();
        }
        var started = await store.StartRunAsync(job.TenantId, job.Id, "admitted-differential", T0.AddHours(1), default, null, BackupTypes.Differential);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);

        await using (var context = fixture.CreatePlatformContext())
        {
            var chain = await context.BackupChains.SingleAsync(item => item.TenantId == agent.TenantId && item.AdmissionState == BackupChainAdmissionState.Active);
            chain.Break(BackupChainBreakReason.RequiredMember, T0.AddHours(1));
            await context.SaveChangesAsync();
        }
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, T0.AddHours(1)))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, T0.AddHours(1));
        await BackupStoreHarness.CompleteAsync(store, claim,
            Success(T0.AddHours(1).AddMinutes(1), Chain(T0.AddHours(1).AddMinutes(1), BackupTypes.Differential)), T0.AddHours(1).AddMinutes(1));

        var run = await store.GetRunAsync(job.TenantId, started.Run!.Id, default);
        Assert.Equal(BackupStatus.Failed, run!.Status);
        Assert.Equal(BackupFailureCodes.ChainBroken, run.TerminalReason);
        await using var check = fixture.CreatePlatformContext();
        Assert.Empty(await check.BackupArtifacts.Where(item => item.TenantId == agent.TenantId && item.AttemptId == claim.Attempt.Id).ToListAsync());
    }

    [Fact]
    public async Task A_copy_only_full_only_job_runs_as_today_and_publishes_no_chain()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "copy-only", T0, Chain(T0.AddMinutes(1), copyOnly: true));

        await using var context = fixture.CreatePlatformContext();
        Assert.Empty(await context.BackupChains.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Single(await context.BackupArtifacts.Where(item => item.TenantId == agent.TenantId).ToListAsync());
        Assert.Equal(BackupStatus.Succeeded, (await store.ListRunsAsync(job.TenantId, job.Id, 10, default)).Single().Status);
    }

    private async Task<BackupJob> AddJobAsync(BackupStoreHarness harness, StoreAgent agent, string database = "Database", bool copyOnly = true, bool chain = false)
    {
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        var configuration = new BackupConfiguration(DatabaseEngines.MsSql, database, "localhost", null, true, null,
            true, false, "default", "", copyOnly, "Preferred", "Preferred")
        { Destinations = [new BackupDestination("local", connection.Id, true) { StorageExecutionLocation = BackupStorageExecutionLocation.Backend }] };
        BackupSchedule Schedule() => BackupSchedule.Create(true, "0 * * * *", "UTC", null, T0);
        var plan = chain
            ? new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.Differential, Schedule()) }
            : new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()) };
        return (await harness.Store().CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, "Admission job", agent.AgentId, configuration, T0, plan: plan), default))!;
    }

    private async Task SeedDiscoveryAsync(StoreAgent agent, string database, string reasonCode)
    {
        await using var context = fixture.CreatePlatformContext();
        var instance = new DiscoveredInstance(Guid.NewGuid(), agent.TenantId, agent.AgentId, "mssql:localhost",
            new InstanceObservation("mssql", "agent", "Local SQL Server", null, "localhost", null, null, null, null, null, null, "reachable", "authenticated", null, "supported", null), T0);
        context.DiscoveredInstances.Add(instance);
        context.DiscoveredDatabases.Add(new DiscoveredDatabase(Guid.NewGuid(), agent.TenantId, instance.Id,
            new DatabaseObservation(database, false, "Online", "unsupported", reasonCode), T0));
        await context.SaveChangesAsync();
    }

    private static async Task CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain? chain = null)
    {
        await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteAsync(store, claim, Success(at.AddMinutes(1), chain ?? Chain(at.AddMinutes(1))), at.AddMinutes(1));
    }

    private static Completion Success(DateTimeOffset at, WireChain chain) =>
        new("Succeeded", null, new BackupArtifactResult(100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", at,
            "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            [new BackupReplicaResult("local", "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)],
            ChainMetadata: chain));

    private static WireChain Chain(DateTimeOffset at, string type = BackupTypes.Full, bool copyOnly = false) => new()
    {
        SourceUtcOffsetMinutes = 0,
        BackupType = type,
        FirstLsn = Lsn,
        LastLsn = Lsn + 10,
        AnchorBaseLsn = Lsn - 1,
        DifferentialBaseLsn = type == BackupTypes.Differential ? Lsn - 1 : null,
        DatabaseFamilyId = Family,
        RecoveryForkId = Fork,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        RecoveryModel = "Full",
        HasBulkLoggedData = false,
        IsCopyOnly = copyOnly,
        DatabaseName = "Database"
    };
}
