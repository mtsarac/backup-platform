using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;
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

    [Theory]
    [InlineData(8, true)]
    [InlineData(11, false)]
    [InlineData(null, false)]
    public async Task A_restore_to_the_end_of_the_last_log_carries_no_stop_time_and_a_time_inside_it_does(int? minutes, bool stops)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "stop-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "stop-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        DateTimeOffset? at = minutes is { } offset ? T0.AddMinutes(offset) : null;
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: at, Latest: at is null), default);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        Assert.Equal(RestoreChainCreateOutcome.Created, (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Outcome);

        var snapshot = RestoreService.ToSnapshot(await RestoreWorld.MustClaimAsync(restoreStore, agent, now));

        Assert.Equal(stops ? at : null, snapshot.StopAt);
    }

    [Fact]
    public async Task A_time_inside_a_log_is_refused_when_the_offset_of_the_source_is_not_known()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "zone-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "zone-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var service = Service(agent.TenantId, now);
        var inside = new RestorePlanPrecheckRequest(At: T0.AddMinutes(8));
        var prechecked = await service.PrecheckAsync(agent.TenantId, job.Id, inside, default);
        await using (var context = fixture.CreatePlatformContext())
            await context.Database.ExecuteSqlAsync($"""UPDATE backup_artifacts SET "SourceUtcOffsetMinutes" = NULL WHERE "TenantId" = {agent.TenantId.Value}""");

        var refused = await service.PrecheckAsync(agent.TenantId, job.Id, inside, default);
        var started = await new RestoreStoreFacade(fixture.Options).CreateChainAsync(ChainCommand(agent, job, prechecked.PrecheckId!.Value, now: now), default);
        var latest = await service.PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(Latest: true), default);

        Assert.Equal(RestorePlanCheckOutcome.Invalid, refused.Outcome);
        Assert.Equal(RestorePlanReasons.SourceTimeZoneUnknown, refused.Reason);
        Assert.Null(refused.PrecheckId);
        Assert.Equal(RestoreSourceRejection.SourceTimeZoneUnknown, started.Rejection);
        Assert.Equal(RestorePlanCheckOutcome.Valid, latest.Outcome);
    }

    [Fact]
    public async Task A_valid_plan_starts_a_chain_restore_with_ordered_parts_and_per_part_access()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "start-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "start-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var target = T0.AddMinutes(8);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        var restoreStore = new RestoreStoreFacade(fixture.Options);

        var created = await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default);

        Assert.Equal(RestoreChainCreateOutcome.Created, created.Outcome);
        var operation = created.Operation!;
        Assert.Equal(target, operation.RequestedTargetTime);
        Assert.Equal(target, operation.EffectiveTargetTime);
        Assert.NotNull(operation.ChainId);
        Assert.Equal([BackupTypes.Full, BackupTypes.TransactionLog], operation.Parts.OrderBy(part => part.Ordinal).Select(part => part.BackupType));
        Assert.Equal([1, 2], operation.Parts.OrderBy(part => part.Ordinal).Select(part => part.Ordinal));
        Assert.Equal(2, operation.Pins.Count(pin => pin.IsActive));
        Assert.NotEqual(operation.Parts[0].ReplicaId, operation.Parts[1].ReplicaId);

        var claim = await RestoreWorld.MustClaimAsync(restoreStore, agent, now);
        Assert.NotNull(claim.PartReplicas);
        Assert.Equal(2, claim.PartReplicas!.Count);
        var snapshot = RestoreService.ToSnapshot(claim);
        Assert.Equal(2, snapshot.Parts.Count);
        Assert.Equal(target, snapshot.StopAt);
        Assert.Equal(operation.Parts.OrderBy(part => part.Ordinal).Select(part => part.ArtifactId), snapshot.Parts.Select(part => part.ArtifactId));
        Assert.Equal(2, snapshot.Parts.Select(part => part.ReplicaId).Distinct().Count());
        Assert.Equal(RestoreTaskProtocol.CurrentVersion, snapshot.Version);
    }

    [Fact]
    public async Task A_data_only_differential_after_a_log_gap_is_dispatched_as_an_ordered_part()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "differential-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var differentialAt = T0.AddMinutes(5);
        await CompleteDifferentialAsync(store, agent, job, "differential-one", differentialAt,
            Chain(differentialAt.AddMinutes(1), type: BackupTypes.Differential, first: ExactLsn, last: ExactLsn + 15));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "differential-log", logAt,
            Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 15, last: ExactLsn + 25));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var target = T0.AddMinutes(8);
        var listing = await new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(agent.TenantId)), new FixedTime(now))
            .ListAsync(agent.TenantId, new RestorePointQuery(job.Id, T0.AddDays(-1), now, target), default);
        Assert.Equal(RestorePointTargetOutcome.Covered, listing.Target!.Outcome);
        Assert.Equal(3, listing.Target.Members.Count);
        var members = await new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(agent.TenantId))
            .ListMembersAsync(agent.TenantId, job.Id, now, default);
        var direct = RestorePlanValidator.Check(listing, members);
        Assert.True(direct.IsValid, direct.Reason);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal([BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog], precheck.Parts.Select(part => part.BackupType));
        var restoreStore = new RestoreStoreFacade(fixture.Options);

        var created = await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default);

        Assert.Equal(RestoreChainCreateOutcome.Created, created.Outcome);
        Assert.Equal([BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog],
            created.Operation!.Parts.OrderBy(part => part.Ordinal).Select(part => part.BackupType));
        var claim = await RestoreWorld.MustClaimAsync(restoreStore, agent, now);
        Assert.Equal(3, claim.PartReplicas!.Count);
        Assert.Equal(3, RestoreService.ToSnapshot(claim).Parts.Count);
    }

    [Fact]
    public async Task A_newer_log_refuses_the_chain_start_and_returns_a_fresh_precheck()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "changed-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var firstLogAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "changed-log-one", firstLogAt, Chain(firstLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var target = T0.AddMinutes(8);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        var secondLogAt = T0.AddMinutes(20);
        await CompleteLogAsync(store, agent, job, "changed-log-two", secondLogAt, Chain(secondLogAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 20, last: ExactLsn + 30));
        var restoreStore = new RestoreStoreFacade(fixture.Options);

        var created = await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default);

        Assert.Equal(RestoreChainCreateOutcome.PlanChanged, created.Outcome);
        Assert.Null(created.Operation);
        Assert.NotNull(created.FreshPrecheck);
        Assert.True(created.FreshPrecheck!.RequiresConfirmation);
        Assert.NotNull(created.FreshPrecheck.PrecheckId);
        Assert.NotEqual(precheck.PrecheckId, created.FreshPrecheck.PrecheckId);
        await using var context = fixture.CreatePlatformContext();
        Assert.False(await context.RestoreOperations.AnyAsync(operation => operation.TenantId == agent.TenantId));
        var storedFresh = await context.RestorePlanPrechecks.AsNoTracking().SingleAsync(prechecked => prechecked.Id == created.FreshPrecheck.PrecheckId!.Value);
        Assert.Null(storedFresh.SupersededByPrecheckId);
        Assert.True((await context.RestorePlanPrechecks.AsNoTracking().SingleAsync(prechecked => prechecked.Id == precheck.PrecheckId!.Value)).IsSuperseded);
    }

    [Fact]
    public async Task A_chain_start_is_tenant_scoped_and_replays_only_its_own_key()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "tenant-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: T0.AddMinutes(1)), default);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        var command = ChainCommand(agent, job, precheck.PrecheckId!.Value, key: "chain-key", now: now);

        var first = await restoreStore.CreateChainAsync(command, default);
        var replay = await restoreStore.CreateChainAsync(command, default);
        var conflict = await restoreStore.CreateChainAsync(command with { RequestFingerprint = new string('b', 64) }, default);
        var foreign = await restoreStore.CreateChainAsync(command with { TenantId = TenantId.New(), IdempotencyKey = "foreign-key" }, default);
        var replace = await restoreStore.CreateChainAsync(command with { IdempotencyKey = "replace-key", Mode = RestoreMode.ReplaceExistingDatabase, OverwriteConfirmed = true }, default);

        Assert.Equal(RestoreChainCreateOutcome.Created, first.Outcome);
        Assert.Equal(RestoreChainCreateOutcome.Replayed, replay.Outcome);
        Assert.Equal(first.Operation!.Id, replay.Operation!.Id);
        Assert.Equal(RestoreChainCreateOutcome.IdempotencyConflict, conflict.Outcome);
        Assert.Equal(RestoreChainCreateOutcome.JobNotFound, foreign.Outcome);
        Assert.Equal(RestoreChainCreateOutcome.Created, replace.Outcome);
        Assert.Equal(RestoreMode.ReplaceExistingDatabase, replace.Operation!.Mode);
        Assert.Equal(RestoreOverwritePolicy.ReplaceExisting, replace.Operation.OverwritePolicy);
    }

    [Fact]
    public async Task Each_applied_part_is_audited_with_its_replica_and_outcome()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "audit-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "audit-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var target = T0.AddMinutes(8);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        var operation = (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Operation!;
        var claim = await RestoreWorld.MustClaimAsync(restoreStore, agent, now);
        await RestoreWorld.StartAsync(restoreStore, claim, now);
        var completion = RestoreInputValidation.ToCompletion(new RestoreTaskCompletionRequest
        {
            LeaseToken = claim.Attempt.LeaseToken!.Value,
            Status = "Succeeded",
            TargetState = "Online",
            Result = new RestoreTaskResult
            {
                Parts = [.. claim.Operation.Parts.OrderBy(part => part.Ordinal).Select(part =>
                    new RestoreTaskPartOutcome(part.Ordinal, part.ArtifactId, part.ReplicaId, part.BackupType, RestoreTaskPartOutcomes.Applied))]
            }
        });

        var outcome = await RestoreWorld.CompleteAsync(restoreStore, claim, now.AddMinutes(1), completion);

        Assert.Equal(BackupPlatform.Application.Backups.BackupMutationResult.Accepted, outcome);
        await using var context = fixture.CreatePlatformContext();
        var audits = await context.AuditEvents.Where(entry => entry.TargetId == operation.Id.ToString("D") && entry.Action == "restore.part.applied").ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit => Assert.Equal(agent.TenantId.Value, audit.TenantId!.Value));
        var auditedReplicas = audits.Select(audit => System.Text.Json.JsonDocument.Parse(audit.DetailsJson).RootElement.GetProperty("replicaId").GetString()).Order().ToArray();
        Assert.Equal(operation.Parts.Select(part => part.ReplicaId.ToString("D")).Order().ToArray(), auditedReplicas);
        Assert.DoesNotContain(audits, audit => audit.DetailsJson.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Cancelling_a_pending_chain_restore_leaves_the_target_untouched_and_releases_every_pin()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "cancel-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "cancel-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: T0.AddMinutes(8)), default);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        var operation = (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Operation!;

        var cancelled = await restoreStore.RequestCancellationAsync(agent.TenantId, operation.Id, now, default);

        Assert.NotNull(cancelled);
        Assert.Equal(RestoreStatus.Cancelled, cancelled!.Status);
        Assert.Equal(RestoreTargetState.NotModified, cancelled.TargetState);
        Assert.All(cancelled.Parts, part => Assert.Equal(RestorePartOutcome.Cancelled, part.Outcome));
        await using var context = fixture.CreatePlatformContext();
        var pins = await context.RestoreReplicaPins.Where(pin => pin.OperationId == operation.Id).ToListAsync();
        Assert.Equal(2, pins.Count);
        Assert.All(pins, pin => Assert.False(pin.IsActive));
    }

    [Fact]
    public async Task Cancelling_a_running_chain_restore_records_the_engine_state_and_the_part_outcomes()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        await CompleteFullAsync(harness, store, agent, job, "running-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        var logAt = T0.AddMinutes(10);
        await CompleteLogAsync(store, agent, job, "running-log", logAt, Chain(logAt.AddMinutes(1), type: BackupTypes.TransactionLog, first: ExactLsn + 10, last: ExactLsn + 20));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: T0.AddMinutes(8)), default);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        var operation = (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Operation!;
        var claim = await RestoreWorld.MustClaimAsync(restoreStore, agent, now);
        await RestoreWorld.StartAsync(restoreStore, claim, now);
        await restoreStore.RequestCancellationAsync(agent.TenantId, operation.Id, now.AddSeconds(1), default);
        var ordered = claim.Operation.Parts.OrderBy(part => part.Ordinal).ToArray();
        var completion = RestoreInputValidation.ToCompletion(new RestoreTaskCompletionRequest
        {
            LeaseToken = claim.Attempt.LeaseToken!.Value,
            Status = "Cancelled",
            FailureCode = RestoreFailureCodes.Cancelled,
            TargetState = "PartiallyRestored",
            Result = new RestoreTaskResult
            {
                Parts = [new RestoreTaskPartOutcome(ordered[0].Ordinal, ordered[0].ArtifactId, ordered[0].ReplicaId, ordered[0].BackupType, RestoreTaskPartOutcomes.Applied),
                    new RestoreTaskPartOutcome(ordered[1].Ordinal, ordered[1].ArtifactId, ordered[1].ReplicaId, ordered[1].BackupType, RestoreTaskPartOutcomes.Cancelled)]
            }
        });

        var outcome = await RestoreWorld.CompleteAsync(restoreStore, claim, now.AddMinutes(1), completion);

        Assert.Equal(BackupPlatform.Application.Backups.BackupMutationResult.Accepted, outcome);
        await using var context = fixture.CreatePlatformContext();
        var stored = await context.RestoreOperations.AsNoTracking().Include(entity => entity.Parts).Include(entity => entity.Attempts)
            .SingleAsync(entity => entity.Id == operation.Id);
        Assert.Equal(RestoreStatus.Cancelled, stored.Status);
        Assert.Equal(RestoreTargetState.PartiallyRestored, stored.TargetState);
        Assert.Equal([RestorePartOutcome.Applied, RestorePartOutcome.Cancelled], stored.Parts.OrderBy(part => part.Ordinal).Select(part => part.Outcome));
        Assert.All(await context.RestoreReplicaPins.Where(pin => pin.OperationId == operation.Id).ToListAsync(), pin => Assert.False(pin.IsActive));
        var actions = await context.AuditEvents.Where(entry => entry.TargetId == operation.Id.ToString("D")).Select(entry => entry.Action).ToListAsync();
        Assert.Contains("restore.part.applied", actions);
        Assert.Contains("restore.part.refused", actions);
    }

    [Fact]
    public async Task A_copy_on_backend_local_storage_is_refused_by_the_start_and_the_precheck_and_not_listed()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        await CompleteFullAsync(harness, store, agent, job, "local-full", T0, Chain(T0.AddMinutes(1), first: ExactLsn, last: ExactLsn + 10));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var target = T0.AddMinutes(1);
        var valid = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, valid.Outcome);
        var localDisk = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, "local");
        await using (var context = fixture.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_replicas SET \"StorageProvider\" = 'local', \"StorageConnectionId\" = {localDisk.Id} WHERE \"TenantId\" = {agent.TenantId.Value}");

        var created = await new RestoreStoreFacade(fixture.Options).CreateChainAsync(ChainCommand(agent, job, valid.PrecheckId!.Value, now: now), default);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id, new RestorePlanPrecheckRequest(At: target), default);
        var listing = await new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(agent.TenantId)), new FixedTime(now))
            .ListAsync(agent.TenantId, new RestorePointQuery(job.Id, T0, now), default);

        Assert.NotEqual(RestoreChainCreateOutcome.Created, created.Outcome);
        Assert.Null(created.Operation);
        Assert.Equal(RestorePlanCheckOutcome.Invalid, precheck.Outcome);
        Assert.Empty(listing.Paths);
        await using var check = fixture.CreatePlatformContext();
        var artifact = await check.BackupArtifacts.AsNoTracking().Include(entity => entity.Replicas).SingleAsync(entity => entity.TenantId == agent.TenantId);
        Assert.Equal(RestoreSourceRejection.NoAccessibleReplica,
            RestoreSourceEvaluator.Evaluate(artifact, artifact.Replicas.Single(), agent.AgentId, now, allowChainTypes: true).Rejection);
    }
    [Fact]
    public async Task A_fractional_full_without_logs_has_one_reachable_whole_second_point()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        var finished = T0.AddHours(1).AddMilliseconds(400);
        await CompleteFullAsync(harness, store, agent, job, "frac-full", T0, Chain(finished, finished: finished, lastValid: finished));
        var now = T0.AddHours(3);
        var listed = await ListAsync(agent, job, now);
        var range = Assert.Single(Assert.Single(listed.Paths).Ranges);
        Assert.Equal(T0.AddHours(1).AddSeconds(1), range.EarliestAt);
        Assert.Equal(range.EarliestAt, range.LatestAt);
        var at = await ListAsync(agent, job, now, at: range.EarliestAt);
        Assert.True(at.Target!.IsCovered);
    }

    [Fact]
    public async Task A_fractional_full_and_differential_without_logs_offers_both_points()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent);
        var fullAt = T0.AddHours(1).AddMilliseconds(400);
        await CompleteFullAsync(harness, store, agent, job, "frac-diff-full", T0, Chain(fullAt, finished: fullAt, lastValid: fullAt));
        var diffAt = T0.AddHours(2).AddMilliseconds(400);
        await CompleteDifferentialAsync(store, agent, job, "frac-diff", diffAt, Chain(diffAt, BackupTypes.Differential,
            last: ExactLsn + 20, finished: diffAt, lastValid: diffAt));
        var now = T0.AddHours(3);
        var listed = await ListAsync(agent, job, now);
        var path = Assert.Single(listed.Paths);
        Assert.Equal([T0.AddHours(1).AddSeconds(1), T0.AddHours(2).AddSeconds(1)], path.Points.Select(point => point.At));
        foreach (var point in path.Points)
            Assert.True((await ListAsync(agent, job, now, at: point.At)).Target!.IsCovered);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, null)]
    [InlineData(true, 0)]
    public async Task Latest_with_a_fractional_log_carries_no_stop_time(bool bulkLogged, int? offsetMinutes)
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        var fullAt = T0.AddMilliseconds(400);
        await CompleteFullAsync(harness, store, agent, job, "frac-latest-full", T0,
            Chain(fullAt, finished: fullAt, lastValid: fullAt, offsetMinutes: offsetMinutes));
        var logAt = T0.AddMinutes(10).AddMilliseconds(400);
        await CompleteLogAsync(store, agent, job, "frac-latest-log", logAt, Chain(logAt, BackupTypes.TransactionLog,
            first: ExactLsn + 10, last: ExactLsn + 20, finished: logAt, lastValid: logAt.AddMilliseconds(-200),
            bulkLogged: bulkLogged, offsetMinutes: offsetMinutes));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id,
            new RestorePlanPrecheckRequest(Latest: true), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        Assert.Equal(RestoreChainCreateOutcome.Created,
            (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Outcome);
        var snapshot = RestoreService.ToSnapshot(await RestoreWorld.MustClaimAsync(restoreStore, agent, now));
        Assert.Null(snapshot.StopAt);
    }

    [Fact]
    public async Task A_fractional_log_end_and_a_whole_second_target_carries_stop_at()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        var logAt = T0.AddMinutes(10).AddMilliseconds(700);
        await CompleteFullAsync(harness, store, agent, job, "stop-full", T0, Chain(T0));
        await CompleteLogAsync(store, agent, job, "stop-log", logAt, Chain(logAt, BackupTypes.TransactionLog,
            first: ExactLsn + 10, last: ExactLsn + 20, finished: logAt, lastValid: logAt, offsetMinutes: 0));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var listed = await ListAsync(agent, job, now);
        Assert.Equal(T0.AddMinutes(10), Assert.Single(Assert.Single(listed.Paths).Ranges).LatestAt);
        var target = T0.AddMinutes(10);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id,
            new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        Assert.Equal(RestoreChainCreateOutcome.Created,
            (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Outcome);
        Assert.Equal(target, RestoreService.ToSnapshot(await RestoreWorld.MustClaimAsync(restoreStore, agent, now)).StopAt);
    }

    [Fact]
    public async Task Latest_with_a_full_ending_point_two_and_a_log_ending_point_nine_uses_both_members()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        var fullAt = T0.AddMilliseconds(200);
        var logAt = T0.AddMilliseconds(900);
        await CompleteFullAsync(harness, store, agent, job, "same-sec-full", T0,
            Chain(fullAt, finished: fullAt, lastValid: fullAt, offsetMinutes: 0));
        await CompleteLogAsync(store, agent, job, "same-sec-log", logAt, Chain(logAt, BackupTypes.TransactionLog,
            first: ExactLsn + 10, last: ExactLsn + 20, finished: logAt, lastValid: logAt, offsetMinutes: 0));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id,
            new RestorePlanPrecheckRequest(Latest: true), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        Assert.Equal([BackupTypes.Full, BackupTypes.TransactionLog], precheck.Parts.Select(part => part.BackupType));
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        Assert.Equal(RestoreChainCreateOutcome.Created,
            (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Outcome);
        Assert.Null(RestoreService.ToSnapshot(await RestoreWorld.MustClaimAsync(restoreStore, agent, now)).StopAt);
    }

    [Fact]
    public async Task A_bulk_logged_gap_ending_on_a_fraction_offers_a_really_covered_whole_second()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        var bulkAt = T0.AddMinutes(10).AddMilliseconds(400);
        var nextAt = T0.AddMinutes(11).AddMilliseconds(200);
        await CompleteFullAsync(harness, store, agent, job, "bulk-frac-full", T0, Chain(T0));
        await CompleteLogAsync(store, agent, job, "bulk-frac-log", bulkAt, Chain(bulkAt, BackupTypes.TransactionLog,
            first: ExactLsn + 10, last: ExactLsn + 20, finished: bulkAt, lastValid: bulkAt, bulkLogged: true, offsetMinutes: 0));
        await CompleteLogAsync(store, agent, job, "bulk-frac-next", nextAt, Chain(nextAt, BackupTypes.TransactionLog,
            first: ExactLsn + 20, last: ExactLsn + 30, finished: nextAt, lastValid: nextAt, offsetMinutes: 0));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var listed = await ListAsync(agent, job, now);
        var start = T0.AddMinutes(10).AddSeconds(1);
        Assert.Equal(start, Assert.Single(listed.Paths).Ranges.Last().EarliestAt);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id,
            new RestorePlanPrecheckRequest(At: start), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        Assert.Equal(RestoreChainCreateOutcome.Created,
            (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Outcome);
        Assert.Null(RestoreService.ToSnapshot(await RestoreWorld.MustClaimAsync(restoreStore, agent, now)).StopAt);
    }

    [Fact]
    public async Task A_bulk_logged_last_log_with_a_fraction_is_offered_and_covered_with_no_stop_at()
    {
        var harness = new BackupStoreHarness(fixture);
        var store = harness.Store();
        var agent = await harness.AddAgentAsync();
        var job = await AddChainJobAsync(harness, agent, BackupStorageExecutionLocation.Agent);
        var logAt = T0.AddMinutes(10).AddMilliseconds(400);
        await CompleteFullAsync(harness, store, agent, job, "bulk-whole-full", T0, Chain(T0, offsetMinutes: 0));
        await CompleteLogAsync(store, agent, job, "bulk-whole-log", logAt, Chain(logAt, BackupTypes.TransactionLog,
            first: ExactLsn + 10, last: ExactLsn + 20, finished: logAt, lastValid: logAt, bulkLogged: true, offsetMinutes: 0));
        await EnableRestoreAsync(agent);
        var now = T0.AddHours(3);
        var target = T0.AddMinutes(10).AddSeconds(1);
        var listed = await ListAsync(agent, job, now);
        Assert.Contains(listed.Paths.SelectMany(path => path.Ranges), range => range.LatestAt == target);
        var at = await ListAsync(agent, job, now, at: target);
        Assert.True(at.Target!.IsCovered);
        var precheck = await Service(agent.TenantId, now).PrecheckAsync(agent.TenantId, job.Id,
            new RestorePlanPrecheckRequest(At: target), default);
        Assert.Equal(RestorePlanCheckOutcome.Valid, precheck.Outcome);
        var restoreStore = new RestoreStoreFacade(fixture.Options);
        Assert.Equal(RestoreChainCreateOutcome.Created,
            (await restoreStore.CreateChainAsync(ChainCommand(agent, job, precheck.PrecheckId!.Value, now: now), default)).Outcome);
        Assert.Null(RestoreService.ToSnapshot(await RestoreWorld.MustClaimAsync(restoreStore, agent, now)).StopAt);
        var after = await ListAsync(agent, job, now, at: target.AddSeconds(1));
        Assert.Equal(RestorePointTargetOutcome.Uncovered, after.Target!.Outcome);
        Assert.Equal(target, after.Target.NearestBefore!.LatestAt);
    }
    private async Task<RestorePointResolution> ListAsync(StoreAgent agent, BackupJob job, DateTimeOffset now, DateTimeOffset? at = null) =>
        await new RestorePointService(new PostgreSqlRestorePointStore(fixture.Options, new MutableTenantContext(agent.TenantId)), new FixedTime(now))
            .ListAsync(agent.TenantId, new RestorePointQuery(job.Id, T0, now, At: at), default);

    private async Task EnableRestoreAsync(StoreAgent agent)
    {
        await using var context = fixture.CreatePlatformContext();
        context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
            RestoreAgentCapability.Identifier, BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
        await context.SaveChangesAsync();
    }

    private static RestoreChainCommand ChainCommand(StoreAgent agent, BackupJob job, Guid precheckId, string? key = null, DateTimeOffset? now = null, string databaseName = "Restored") =>
        new(agent.TenantId, job.Id, precheckId, agent.AgentId, new RestoreTarget("sql-target", 1433, true, null, true, false), databaseName,
            RestoreMode.NewDatabase, false, RestoreOptions.Default, key ?? Guid.NewGuid().ToString("N"), new string('a', 64), null, now ?? T0.AddHours(3));

    private RestorePlanPrecheckService Service(TenantId tenantId, DateTimeOffset now) =>
        new(new PostgreSqlRestorePlanPrecheckStore(fixture.Options, new MutableTenantContext(tenantId)), new FixedTime(now));

    private static async Task CompleteFullAsync(BackupStoreHarness harness, RunStoreFacade store, StoreAgent agent, BackupJob job,
        string key, DateTimeOffset at, WireChain chain)
    {
        await harness.StartRunAsync(store, job, key, at);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteWithCentralAsync(store, claim, Success(at.AddMinutes(1), chain, job.Configuration.Destinations[0].StorageProvider), at.AddMinutes(1));
    }

    private static async Task CompleteLogAsync(RunStoreFacade store, StoreAgent agent, BackupJob job, string key, DateTimeOffset at, WireChain chain)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.TransactionLog);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteWithCentralAsync(store, claim, Success(at.AddMinutes(1), chain, job.Configuration.Destinations[0].StorageProvider), at.AddMinutes(1));
    }

    private static async Task CompleteDifferentialAsync(RunStoreFacade store, StoreAgent agent, BackupJob job, string key, DateTimeOffset at, WireChain chain)
    {
        var started = await store.StartRunAsync(job.TenantId, job.Id, key, at, default, null, BackupTypes.Differential);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await BackupStoreHarness.ClaimAsync(store, agent, at))!;
        await BackupStoreHarness.StartAttemptAsync(store, claim, at);
        await BackupStoreHarness.CompleteWithCentralAsync(store, claim, Success(at.AddMinutes(1), chain, job.Configuration.Destinations[0].StorageProvider), at.AddMinutes(1));
    }

    private async Task<BackupJob> AddChainJobAsync(BackupStoreHarness harness, StoreAgent agent,
        BackupStorageExecutionLocation execution = BackupStorageExecutionLocation.Backend)
    {
        var provider = execution == BackupStorageExecutionLocation.Agent ? "local" : "central";
        var connection = await BackupStoreHarness.EnsureConnectionAsync(fixture, agent.TenantId, provider);
        var configuration = new BackupConfiguration(DatabaseEngines.MsSql, "Database", "localhost", null, true, null,
            true, false, "default", "", false, "Preferred", "Preferred")
        { Destinations = [new BackupDestination(provider, connection.Id, true) { StorageExecutionLocation = execution }] };
        BackupSchedule Schedule() => BackupSchedule.Create(true, "0 * * * *", "UTC", null, T0);
        var plan = new[] { BackupPlanEntry.Create(BackupTypes.Full, Schedule()), BackupPlanEntry.Create(BackupTypes.Differential, Schedule()), BackupPlanEntry.Create(BackupTypes.TransactionLog, Schedule()) };
        await using (var context = fixture.CreatePlatformContext())
        {
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.log", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            context.AgentCapabilities.Add(new BackupPlatform.Agents.Capabilities.AgentCapabilityRecord(agent.AgentId, agent.TenantId,
                "mssql.backup.differential", BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, null, "fixture", T0));
            await context.SaveChangesAsync();
        }
        return (await harness.Store().CreateJobAsync(new BackupJob(Guid.NewGuid(), agent.TenantId, "Chain job", agent.AgentId, configuration, T0, plan: plan), default))!;
    }

    private static Completion Success(DateTimeOffset at, WireChain chain, string provider) =>
        new("Succeeded", null, new BackupArtifactResult(100, BackupStoreHarness.SourceHash, BackupStoreHarness.ArtifactHash, "sha256", at,
            "{\"Engine\":\"mssql\",\"DatabaseName\":\"Database\"}", "{\"CopyOnly\":false}",
            [new BackupReplicaResult(provider, "default", "tenant/job/run/attempt/backup.bak", 100, BackupStoreHarness.ArtifactHash, "sha256", "Verified", "ReadBack", at, at)],
            ChainMetadata: chain));

    private static WireChain Chain(DateTimeOffset at, string type = BackupTypes.Full, decimal? first = null, decimal? last = null,
        DateTimeOffset? finished = null, DateTimeOffset? lastValid = null, bool bulkLogged = false, int? offsetMinutes = 0, decimal? differentialBase = null) => new()
    {
        SourceUtcOffsetMinutes = offsetMinutes,
        BackupType = type,
        FirstLsn = first ?? ExactLsn,
        LastLsn = last ?? ExactLsn + 10,
        AnchorBaseLsn = ExactLsn - 1,
        DifferentialBaseLsn = differentialBase ?? (type == BackupTypes.Differential ? ExactLsn : ExactLsn - 2),
        DatabaseFamilyId = Family,
        RecoveryForkId = Fork,
        ForkPointLsn = ExactLsn - 3,
        BackupFinishedAt = finished ?? at,
        LastValidRestoreTime = lastValid ?? at,
        RecoveryModel = "Full",
        HasBulkLoggedData = bulkLogged,
        IsCopyOnly = false,
        DatabaseName = "Database"
    };
}
