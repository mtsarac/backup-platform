using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.ManagedService.Subscriptions;
using BackupPlatform.Notifications;
using Microsoft.EntityFrameworkCore;
using static BackupPlatform.IntegrationTests.BackupStoreHarness;

namespace BackupPlatform.IntegrationTests.Notifications;

public sealed class NotificationDetectionIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlFixture _database = new();
    private NotificationWorld _world = null!;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        _world = new NotificationWorld(_database, new DateTimeOffset(2026, 12, 4, 2, 30, 0, TimeSpan.Zero));
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    private BackupStoreHarness Kit => _world.Quota.Harness;
    private DateTimeOffset Now => _world.Clock.GetUtcNow();

    private async Task<(StoreAgent Agent, BackupJob Job)> AgentWithJobAsync(IEnumerable<BackupPlanEntry>? plan = null, DateTimeOffset? createdAt = null)
    {
        var agent = await Kit.AddAgentAsync();
        var job = await Kit.AddJobAsync(agent, retry: new BackupRetryPolicy { MaxAttempts = 1 }, createdAt: createdAt ?? Now, plan: plan);
        await _world.AddEmailAsync(agent.TenantId);
        await _world.EnableAsync(agent.TenantId);
        return (agent, job);
    }

    private BackupPlanEntry WeeklySchedule() =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(true, "0 2 * * 0", "UTC", null, Now.AddDays(-30)));

    private static BackupPlanEntry DailySchedule(DateTimeOffset from) =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(true, "0 2 * * *", "UTC", null, from));

    private static BackupPlanEntry WeekdaySchedule(DateTimeOffset from) =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(true, "0 2 * * 1-5", "UTC", null, from));

    private async Task SucceedAsync(StoreAgent agent, BackupJob job, DateTimeOffset at)
    {
        var store = Kit.Store();
        await Kit.StartRunAsync(store, job, $"ok-{Guid.NewGuid():N}", at);
        var claim = await ClaimAsync(store, agent, at);
        await StartAttemptAsync(store, claim!, at);
        await CompleteAsync(store, claim!, Success(at), at);
    }

    private async Task PauseRunAsync(StoreAgent agent, BackupJob job, DateTimeOffset at)
    {
        var store = Kit.Store();
        var run = await Kit.StartRunAsync(store, job, $"pause-{Guid.NewGuid():N}", at);
        var claim = await ClaimAsync(store, agent, at);
        await StartAttemptAsync(store, claim!, at);
        await CompleteAsync(store, claim!, Paused(), at);
        await using var context = _database.CreatePlatformContext();
        Assert.Equal(BackupStatus.Paused, (await context.BackupRuns.AsNoTracking().SingleAsync(row => row.Id == run.Id)).Status);
    }

    private async Task<List<NotificationEvent>> StaleEventsAsync(StoreAgent agent) =>
        (await _world.EventsAsync(agent.TenantId)).Where(item => item.Type == NotificationEventTypes.BackupStale).ToList();

    private async Task FailRunAsync(StoreAgent agent, BackupJob job, DateTimeOffset at)
    {
        var store = Kit.Store();
        await Kit.StartRunAsync(store, job, $"fail-{Guid.NewGuid():N}", at);
        var claim = await ClaimAsync(store, agent, at);
        await StartAttemptAsync(store, claim!, at);
        await CompleteAsync(store, claim!, Failed(BackupFailureCodes.InvalidConfiguration), at);
    }

    private Task<int> SweepAsync() => _world.Engine().SweepAsync(default);

    [Fact]
    public async Task A_failed_run_is_announced_once_with_only_a_stable_code_and_older_failures_stay_history()
    {
        var (agent, job) = await AgentWithJobAsync();
        var tenant = agent.TenantId;
        await FailRunAsync(agent, job, Now.AddHours(-2));
        await FailRunAsync(agent, job, Now.AddMinutes(5));
        _world.Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        var e = Assert.Single(await _world.EventsAsync(tenant));
        Assert.Equal((NotificationEventTypes.BackupFailed, NotificationPhase.Raised, NotificationSeverity.Critical, "Database"), (e.Type, e.Phase, e.Severity, e.SubjectName));
        Assert.Equal(BackupFailureCodes.InvalidConfiguration, e.Facts["code"]);
        Assert.Single(await _world.DeliveriesAsync(tenant));
    }

    [Fact]
    public async Task Concurrent_sweeps_on_several_nodes_announce_each_fact_exactly_once()
    {
        var (agent, job) = await AgentWithJobAsync();
        await _world.HeartbeatAsync(agent, Now.AddHours(-3));
        await FailRunAsync(agent, job, Now.AddMinutes(1));
        await FailRunAsync(agent, job, Now.AddMinutes(2));
        _world.Clock.Advance(TimeSpan.FromMinutes(10));

        var written = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => _world.Engine().SweepAsync(default))));
        await SweepAsync();

        var events = await _world.EventsAsync(agent.TenantId);
        Assert.Equal(3, events.Count);
        Assert.Equal(3, events.Select(e => e.DedupKey).Distinct().Count());
        Assert.Equal(3, (await _world.DeliveriesAsync(agent.TenantId)).Count);
        Assert.Equal(3, written.Sum());
    }

    [Fact]
    public async Task An_agent_that_goes_silent_is_announced_after_the_threshold_and_its_return_is_announced_once()
    {
        var (agent, _) = await AgentWithJobAsync();
        var start = Now;
        await _world.HeartbeatAsync(agent, start);

        _world.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(1, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(0, await SweepAsync());

        await _world.HeartbeatAsync(agent, Now);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        var events = await _world.EventsAsync(agent.TenantId);
        Assert.Equal([NotificationPhase.Raised, NotificationPhase.Recovered], events.Select(e => e.Phase));
        Assert.Equal("minutes", Assert.Single(events[0].Facts.Keys));
        Assert.Equal(events[0].SubjectId, events[1].SubjectId);
    }

    [Fact]
    public async Task A_revoked_or_never_seen_agent_is_not_reported_offline()
    {
        var (agent, _) = await AgentWithJobAsync();
        await Kit.AddAgentToAsync(agent.TenantId);
        await _world.HeartbeatAsync(agent, Now.AddHours(-5));
        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE agents SET \"Status\" = 4 WHERE \"Id\" = {agent.AgentId.Value}");

        Assert.Equal(0, await SweepAsync());
        Assert.Empty(await _world.EventsAsync(agent.TenantId));
    }

    [Fact]
    public async Task An_offline_agent_that_is_revoked_ends_its_condition_silently_while_another_agents_real_return_is_still_announced()
    {
        var (revoked, _) = await AgentWithJobAsync();
        var returning = new StoreAgent(revoked.TenantId, await Kit.AddAgentToAsync(revoked.TenantId));
        await _world.HeartbeatAsync(revoked, Now);
        await _world.HeartbeatAsync(returning, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(2, await SweepAsync());

        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE agents SET \"Status\" = 4 WHERE \"Id\" = {revoked.AgentId.Value}");
        await _world.HeartbeatAsync(returning, Now);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        var events = await _world.EventsAsync(revoked.TenantId);
        var recovery = Assert.Single(events, e => e.Phase == NotificationPhase.Recovered);
        Assert.Equal(returning.AgentId.Value, recovery.SubjectId);
        Assert.Equal(2, events.Count(e => e.Phase == NotificationPhase.Raised));
        await using var check = _database.CreatePlatformContext();
        Assert.All(await check.NotificationConditions.AsNoTracking().Where(c => c.TenantId == revoked.TenantId).ToListAsync(), c => Assert.False(c.IsActive));
    }

    [Fact]
    public async Task A_stale_job_that_is_disabled_ends_its_condition_silently_and_one_that_succeeds_again_is_announced()
    {
        var (agent, job) = await AgentWithJobAsync([WeeklySchedule()]);
        await SucceedAsync(agent, job, Now);
        _world.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, await SweepAsync());

        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_jobs SET \"Enabled\" = false WHERE \"Id\" = {job.Id}");
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        Assert.Equal([NotificationPhase.Raised], (await _world.EventsAsync(agent.TenantId)).Select(e => e.Phase));

        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_jobs SET \"Enabled\" = true WHERE \"Id\" = {job.Id}");
        _world.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(1, await SweepAsync());
        await SucceedAsync(agent, job, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await SweepAsync());

        Assert.Equal([NotificationPhase.Raised, NotificationPhase.Raised, NotificationPhase.Recovered], (await _world.EventsAsync(agent.TenantId)).Select(e => e.Phase));
    }

    [Fact]
    public async Task The_retired_check_never_reports_a_subject_that_is_still_in_service_and_reports_unknown_ones()
    {
        var (agent, job) = await AgentWithJobAsync([WeeklySchedule()]);
        await SucceedAsync(agent, job, Now);
        var manualJob = await Kit.AddJobAsync(agent);
        var source = _world.Source();
        var ghost = Guid.NewGuid();

        var agents = await source.RetiredSubjectsAsync(agent.TenantId, NotificationEventTypes.AgentOffline, [agent.AgentId.Value, ghost], default);
        var jobs = await source.RetiredSubjectsAsync(agent.TenantId, NotificationEventTypes.BackupStale, [job.Id, manualJob.Id, ghost], default);
        var otherTenant = await source.RetiredSubjectsAsync(await Kit.AddTenantAsync(), NotificationEventTypes.AgentOffline, [agent.AgentId.Value], default);
        var quota = await source.RetiredSubjectsAsync(agent.TenantId, NotificationEventTypes.QuotaCritical, [agent.TenantId.Value], default);

        Assert.Equal([ghost], agents);
        Assert.Equal([manualJob.Id, ghost], jobs);
        Assert.Equal([agent.AgentId.Value], otherTenant);
        Assert.Empty(quota);
    }

    [Fact]
    public async Task A_stale_job_whose_backup_time_changed_ends_its_warning_without_a_recovered_mail()
    {
        var (agent, job) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now);
        _world.Clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(1, await SweepAsync());

        await _world.Quota.ScheduleStore().ModifyJobAsync(agent.TenantId, job.Id,
            target => target.ChangeEntry(BackupTypes.Full, target.FullEntry.Schedule.Change(true, "0 3 * * *", "UTC", null, Now)),
            default, null, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        Assert.Equal([NotificationPhase.Raised], (await StaleEventsAsync(agent)).Select(item => item.Phase));
    }

    [Fact]
    public async Task A_stale_job_with_its_schedule_switched_off_ends_its_warning_without_a_recovered_mail()
    {
        var (agent, job) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now);
        _world.Clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(1, await SweepAsync());

        await _world.Quota.ScheduleStore().ModifyJobAsync(agent.TenantId, job.Id,
            target => target.ChangeEntry(BackupTypes.Full, target.FullEntry.Schedule.Change(false, target.FullEntry.Schedule.CronExpression,
                target.FullEntry.Schedule.TimeZoneId, target.FullEntry.Schedule.MissedRunGracePeriod, Now)),
            default, null, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        Assert.Equal([NotificationPhase.Raised], (await StaleEventsAsync(agent)).Select(item => item.Phase));
    }

    [Fact]
    public async Task A_nightly_job_that_fails_every_night_gets_one_stale_warning_and_no_resolved_mail()
    {
        var (agent, job) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))], Now.AddDays(-3));
        await FailRunAsync(agent, job, Now.AddDays(-2).AddMinutes(5));
        await FailRunAsync(agent, job, Now.AddDays(-1).AddMinutes(5));
        await FailRunAsync(agent, job, Now);
        await SweepAsync();
        await SweepAsync();

        var stale = Assert.Single(await StaleEventsAsync(agent));
        Assert.Equal(NotificationPhase.Raised, stale.Phase);
        Assert.DoesNotContain(await _world.EventsAsync(agent.TenantId), item => item.Phase == NotificationPhase.Recovered);

        _world.Clock.Advance(TimeSpan.FromHours(1));
        await FailRunAsync(agent, job, Now);
        await SweepAsync();

        var afterFailure = Assert.Single(await StaleEventsAsync(agent));
        Assert.Equal(NotificationPhase.Raised, afterFailure.Phase);
        Assert.DoesNotContain(await _world.EventsAsync(agent.TenantId), item => item.Phase == NotificationPhase.Recovered);
    }

    [Fact]
    public async Task A_job_with_a_paused_run_is_warned_after_twenty_four_hours()
    {
        var (agent, job) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now);
        await PauseRunAsync(agent, job, Now);

        _world.Clock.Advance(TimeSpan.FromHours(46).Add(TimeSpan.FromMinutes(30)));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await SweepAsync());
        Assert.Equal([NotificationPhase.Raised], (await StaleEventsAsync(agent)).Select(item => item.Phase));
    }

    [Fact]
    public async Task A_weekly_job_is_not_warned_between_its_runs_and_is_stale_after_a_missed_run()
    {
        var (agent, job) = await AgentWithJobAsync([WeeklySchedule()]);
        await SucceedAsync(agent, job, Now);

        _world.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromDays(1).Add(TimeSpan.FromMinutes(30)));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await SweepAsync());
        Assert.Equal([NotificationPhase.Raised], (await StaleEventsAsync(agent)).Select(item => item.Phase));
    }

    [Fact]
    public async Task A_new_success_resolves_the_stale_warning()
    {
        var (agent, job) = await AgentWithJobAsync([WeeklySchedule()]);
        await SucceedAsync(agent, job, Now.AddDays(-3));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromDays(5));
        Assert.Equal(1, await SweepAsync());

        await SucceedAsync(agent, job, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await SweepAsync());

        var events = await StaleEventsAsync(agent);
        Assert.Equal([NotificationPhase.Raised, NotificationPhase.Recovered], events.Select(item => item.Phase));
        Assert.True(long.Parse(events[0].Facts["hours"]) >= 168);
    }

    [Fact]
    public async Task A_job_is_not_stale_until_more_than_twenty_four_hours_after_the_first_due_run()
    {
        var (agent, job) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now);

        _world.Clock.Advance(TimeSpan.FromHours(46).Add(TimeSpan.FromMinutes(30)));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await SweepAsync());
        var stale = Assert.Single(await StaleEventsAsync(agent));
        Assert.True(long.Parse(stale.Facts["hours"]) >= 48);
    }

    [Fact]
    public async Task A_weekday_schedule_stays_fresh_over_the_weekend_and_turns_stale_after_a_missed_run_plus_a_day()
    {
        var (agent, job) = await AgentWithJobAsync([WeekdaySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now);

        _world.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(24).Add(TimeSpan.FromMinutes(35)));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(1, await SweepAsync());
        Assert.Single(await StaleEventsAsync(agent));
    }

    [Fact]
    public async Task A_manual_job_is_never_called_stale_and_a_scheduled_job_that_never_succeeded_is_stale_after_its_first_due_run_plus_a_day()
    {
        var (manualAgent, _) = await AgentWithJobAsync();
        var (oldAgent, _) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))], Now.AddDays(-3));
        var (newAgent, _) = await AgentWithJobAsync([DailySchedule(Now.AddDays(-30))], Now.AddHours(-1));

        Assert.Equal(1, await SweepAsync());
        Assert.Empty(await StaleEventsAsync(manualAgent));
        Assert.Empty(await StaleEventsAsync(newAgent));
        var events = await StaleEventsAsync(oldAgent);
        Assert.Equal([NotificationPhase.Raised], events.Select(e => e.Phase));
        Assert.True(long.Parse(events[0].Facts["hours"]) >= 72);
    }

    [Fact]
    public async Task A_disabled_job_is_never_called_stale()
    {
        var (agent, job) = await AgentWithJobAsync([WeeklySchedule()]);
        await SucceedAsync(agent, job, Now.AddDays(-8));
        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_jobs SET \"Enabled\" = false WHERE \"Id\" = {job.Id}");

        Assert.Equal(0, await SweepAsync());
    }

    [Fact]
    public async Task A_latest_backup_that_lost_its_verified_copies_is_reported_until_they_are_back()
    {
        var (agent, job) = await AgentWithJobAsync();
        var store = Kit.Store();
        await Kit.StartRunAsync(store, job, "ok", Now);
        var claim = await ClaimAsync(store, agent, Now);
        await StartAttemptAsync(store, claim!, Now);
        await CompleteAsync(store, claim!, Success(Now), Now);
        Assert.Equal(0, await SweepAsync());

        await SetReplicaStatusAsync(agent, "Quarantined");
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());
        await SetReplicaStatusAsync(agent, "Available");
        Assert.Equal(1, await SweepAsync());

        var events = await _world.EventsAsync(agent.TenantId);
        Assert.Equal([NotificationPhase.Raised, NotificationPhase.Recovered], events.Select(e => e.Phase));
        Assert.Equal((NotificationSeverity.Critical, "insufficient"), (events[0].Severity, events[0].Facts["status"]));
    }

    private static BackupPlatform.Application.Backups.BackupCompletion SizedSuccess(long sizeBytes, DateTimeOffset at)
    {
        var request = Success(at);
        return request with { Artifact = request.Artifact! with { SizeBytes = sizeBytes, Replicas = [request.Artifact!.Replicas[0] with { SizeBytes = sizeBytes }] } };
    }

    private async Task<Guid> CompleteRunAsync(StoreAgent agent, BackupJob job, long sizeBytes, DateTimeOffset at)
    {
        var store = Kit.Store();
        var started = await store.StartRunAsync(agent.TenantId, job.Id, $"run-{Guid.NewGuid():N}", at, default);
        Assert.Equal(BackupStartOutcome.Started, started.Outcome);
        var claim = (await ClaimAsync(store, agent, at))!;
        await StartAttemptAsync(store, claim, at);
        await CompleteAsync(store, claim, SizedSuccess(sizeBytes, at), at);
        return started.Run!.Id;
    }

    [Fact]
    public async Task A_full_backup_smaller_than_half_of_the_previous_full_one_is_warned_once_with_both_sizes()
    {
        var (agent, job) = await AgentWithJobAsync();
        await CompleteRunAsync(agent, job, 10_000_000_000L, Now.AddSeconds(1));
        _world.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0, await SweepAsync());

        var small = await CompleteRunAsync(agent, job, 4_000_000_000L, Now.AddSeconds(1));
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        var e = Assert.Single(await _world.EventsAsync(agent.TenantId));
        Assert.Equal((NotificationEventTypes.BackupSizeSmall, NotificationPhase.Raised, NotificationSeverity.Warning, "Database"), (e.Type, e.Phase, e.Severity, e.SubjectName));
        Assert.Equal($"{NotificationEventTypes.BackupSizeSmall}:{small:N}", e.DedupKey);
        Assert.Equal("10000000000", e.Facts["previousSizeBytes"]);
        Assert.Equal("4000000000", e.Facts["sizeBytes"]);
        Assert.Single(await _world.DeliveriesAsync(agent.TenantId));
    }

    [Fact]
    public async Task A_full_backup_at_least_half_of_the_previous_full_one_is_not_warned()
    {
        var (agent, job) = await AgentWithJobAsync();
        await CompleteRunAsync(agent, job, 10_000_000_000L, Now.AddSeconds(1));
        await CompleteRunAsync(agent, job, 6_000_000_000L, Now.AddSeconds(2));
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, await SweepAsync());
        Assert.Empty(await _world.EventsAsync(agent.TenantId));
    }

    [Fact]
    public async Task A_failed_run_between_two_full_backups_is_ignored()
    {
        var (agent, job) = await AgentWithJobAsync();
        await CompleteRunAsync(agent, job, 10_000_000_000L, Now.AddSeconds(1));
        await FailRunAsync(agent, job, Now.AddSeconds(2));
        await CompleteRunAsync(agent, job, 4_000_000_000L, Now.AddSeconds(3));
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        await SweepAsync();
        var e = Assert.Single(await _world.EventsAsync(agent.TenantId), item => item.Type == NotificationEventTypes.BackupSizeSmall);
        Assert.Equal("10000000000", e.Facts["previousSizeBytes"]);
        Assert.Equal("4000000000", e.Facts["sizeBytes"]);
        Assert.Equal(0, await SweepAsync());
    }

    [Theory]
    [InlineData(BackupTypes.Differential)]
    [InlineData(BackupTypes.TransactionLog)]
    public async Task A_small_other_backup_type_after_a_large_full_backup_is_not_compared(string backupType)
    {
        var (agent, job) = await AgentWithJobAsync();
        await CompleteRunAsync(agent, job, 10_000_000_000L, Now.AddSeconds(1));
        var small = await CompleteRunAsync(agent, job, 4_000_000_000L, Now.AddSeconds(2));
        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_runs SET \"BackupType\" = {backupType} WHERE \"Id\" = {small}");
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, await SweepAsync());
        Assert.Empty(await _world.EventsAsync(agent.TenantId));
    }

    private async Task SetReplicaStatusAsync(StoreAgent agent, string status)
    {
        await using var context = _database.CreatePlatformContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_replicas SET \"Status\" = {status} WHERE \"TenantId\" = {agent.TenantId.Value}");
    }

    [Fact]
    public async Task A_tenant_close_to_its_quota_is_reported_and_one_with_headroom_is_not()
    {
        var quota = _world.Quota;
        var tight = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb);
        var roomy = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb);
        foreach (var agent in new[] { tight, roomy })
        {
            await _world.AddEmailAsync(agent.TenantId);
            await _world.EnableAsync(agent.TenantId);
        }
        var store = quota.RunStore();
        await quota.PublishAsync(store, tight, await quota.JobAsync(tight), 9_500_000_000, [new ReplicaSpec("central", "default")], Now);
        await quota.PublishAsync(store, roomy, await quota.JobAsync(roomy), 1_000_000_000, [new ReplicaSpec("central", "default")], Now);

        Assert.Equal(2, await SweepAsync());

        var events = await _world.EventsAsync(tight.TenantId);
        Assert.Equal(new[] { ("critical", NotificationSeverity.Critical), ("warning", NotificationSeverity.Warning) }, events.Select(e => (e.Facts["state"], e.Severity)).OrderBy(x => x.Item1).ToArray());
        Assert.All(events, e => Assert.Equal((NotificationEventTypes.QuotaCritical, "95"), (e.Type, e.Facts["percent"])));
        Assert.Empty(await _world.EventsAsync(roomy.TenantId));
    }

    [Fact]
    public async Task Each_quota_threshold_is_announced_once_when_it_is_crossed()
    {
        var quota = _world.Quota;
        var agent = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb);
        await _world.AddEmailAsync(agent.TenantId);
        await _world.EnableAsync(agent.TenantId);
        var store = quota.RunStore();
        var central = new[] { new ReplicaSpec("central", "default") };

        async Task<List<string>> StatesAsync() => [.. (await _world.EventsAsync(agent.TenantId)).Where(e => e.Phase == NotificationPhase.Raised).Select(e => e.Facts["state"])];

        await quota.PublishAsync(store, agent, await quota.JobAsync(agent, createdAt: Now), 7_900_000_000, central, Now);
        Assert.Equal(0, await SweepAsync());
        await quota.PublishAsync(store, agent, await quota.JobAsync(agent, createdAt: Now), 100_000_000, central, Now);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());
        Assert.Equal(["warning"], await StatesAsync());
        await quota.PublishAsync(store, agent, await quota.JobAsync(agent, createdAt: Now), 1_000_000_000, central, Now);
        Assert.Equal(1, await SweepAsync());
        await quota.PublishAsync(store, agent, await quota.JobAsync(agent, createdAt: Now), 1_000_000_000, central, Now);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());
        Assert.Equal(["critical", "exceeded", "warning"], (await StatesAsync()).Order().ToArray());
        Assert.Equal(["100", "80", "90"], (await _world.EventsAsync(agent.TenantId)).Select(e => e.Facts["percent"]).Order().ToArray());
        _world.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(0, await SweepAsync());
        await AdmissionTestKit.SetOverrideAsync(quota, agent.TenantId, StorageLimitOverride.Limited(20 * QuotaWorld.Gb));
        Assert.Equal(3, await SweepAsync());
        await AdmissionTestKit.SetOverrideAsync(quota, agent.TenantId, StorageLimitOverride.Limited(10 * QuotaWorld.Gb));
        Assert.Equal(3, await SweepAsync());
        Assert.Equal(6, (await StatesAsync()).Count);
    }

    [Fact]
    public async Task Quota_notifications_follow_the_policy_thresholds_and_count_reserved_space()
    {
        var quota = _world.Quota;
        var policyKey = await AdmissionTestKit.CreatePolicyAsync(quota, QuotaAccountingMode.LogicalArtifactBytes, warning: 50, critical: 70);
        var agent = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb, policyKey: policyKey);
        await _world.AddEmailAsync(agent.TenantId);
        await _world.EnableAsync(agent.TenantId);
        await quota.Usage().GetQuotaStatusAsync(agent.TenantId, Now, default);

        await quota.CorruptUsageAsync(agent.TenantId, 4 * QuotaWorld.Gb, QuotaWorld.Gb / 2);
        Assert.Equal(0, await SweepAsync());

        await quota.CorruptUsageAsync(agent.TenantId, 4 * QuotaWorld.Gb, 1 * QuotaWorld.Gb);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal([("warning", "50")], (await _world.EventsAsync(agent.TenantId)).Select(e => (State: e.Facts["state"], Percent: e.Facts["percent"])).ToArray());

        await quota.CorruptUsageAsync(agent.TenantId, 6 * QuotaWorld.Gb, 1 * QuotaWorld.Gb);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal([("critical", "70"), ("warning", "50")],
            (await _world.EventsAsync(agent.TenantId)).Select(e => (State: e.Facts["state"], Percent: e.Facts["percent"])).OrderBy(x => x.State).ToArray());
    }

    [Fact]
    public async Task Another_tenants_facts_never_become_this_tenants_notifications()
    {
        var (agentA, jobA) = await AgentWithJobAsync();
        var (agentB, _) = await AgentWithJobAsync();
        await FailRunAsync(agentA, jobA, Now.AddMinutes(1));
        _world.Clock.Advance(TimeSpan.FromMinutes(10));

        await SweepAsync();

        Assert.Single(await _world.EventsAsync(agentA.TenantId));
        Assert.Empty(await _world.EventsAsync(agentB.TenantId));
        Assert.Empty(await _world.DeliveriesAsync(agentB.TenantId));
    }

    [Fact]
    public async Task A_policy_that_is_switched_off_stops_detection_and_a_disabled_channel_receives_nothing_new()
    {
        var (agent, job) = await AgentWithJobAsync();
        var channel = (await _world.Admin().ListChannelsAsync(agent.TenantId, default))!.Single();
        await _world.Admin().SetEnabledAsync(agent.TenantId, channel.Id, false, _world.Actor, default);
        await FailRunAsync(agent, job, Now.AddMinutes(1));
        _world.Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(0, await SweepAsync());
        await _world.Admin().SetEnabledAsync(agent.TenantId, channel.Id, true, _world.Actor, default);
        Assert.Equal(1, await SweepAsync());
        await _world.Admin().UpdatePolicyAsync(agent.TenantId, new PolicyCommand(false, true), _world.Actor, default);
        await FailRunAsync(agent, job, Now.AddMinutes(1));
        Assert.Equal(0, await SweepAsync());
    }
}
