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

    private async Task<(StoreAgent Agent, BackupJob Job)> AgentWithJobAsync(string[]? types = null, IEnumerable<BackupPlanEntry>? plan = null, DateTimeOffset? createdAt = null)
    {
        var agent = await Kit.AddAgentAsync();
        var job = await Kit.AddJobAsync(agent, retry: new BackupRetryPolicy { MaxAttempts = 1 }, plan: plan, createdAt: createdAt);
        await _world.AddEmailAsync(agent.TenantId);
        await _world.EnableAsync(agent.TenantId, types);
        return (agent, job);
    }

    private BackupPlanEntry WeeklySchedule() =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(true, "0 2 * * 0", "UTC", null, Now.AddDays(-30)));

    private static BackupPlanEntry WeekdaySchedule(DateTimeOffset from) =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(true, "0 2 * * 1-5", "UTC", null, from));

    private static BackupPlanEntry DailySchedule(DateTimeOffset from) =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(true, "0 2 * * *", "UTC", null, from));

    private async Task SucceedAsync(StoreAgent agent, BackupJob job, DateTimeOffset at)
    {
        var store = Kit.Store();
        await Kit.StartRunAsync(store, job, $"ok-{Guid.NewGuid():N}", at);
        var claim = await ClaimAsync(store, agent, at);
        await StartAttemptAsync(store, claim!, at);
        await CompleteAsync(store, claim!, Success(at), at);
    }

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
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupFailed]);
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
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupFailed, NotificationEventTypes.AgentOffline]);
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
        var (agent, _) = await AgentWithJobAsync([NotificationEventTypes.AgentOffline]);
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
        var (agent, _) = await AgentWithJobAsync([NotificationEventTypes.AgentOffline]);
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
        var (revoked, _) = await AgentWithJobAsync([NotificationEventTypes.AgentOffline]);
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
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [WeeklySchedule()]);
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
        var (agent, job) = await AgentWithJobAsync();
        var source = _world.Source();
        var ghost = Guid.NewGuid();

        var agents = await source.RetiredSubjectsAsync(agent.TenantId, NotificationEventTypes.AgentOffline, [agent.AgentId.Value, ghost], default);
        var jobs = await source.RetiredSubjectsAsync(agent.TenantId, NotificationEventTypes.BackupStale, [job.Id, ghost], default);
        var otherTenant = await source.RetiredSubjectsAsync(await Kit.AddTenantAsync(), NotificationEventTypes.AgentOffline, [agent.AgentId.Value], default);
        var quota = await source.RetiredSubjectsAsync(agent.TenantId, NotificationEventTypes.QuotaCritical, [agent.TenantId.Value], default);

        Assert.Equal([ghost], agents);
        Assert.Equal([ghost], jobs);
        Assert.Equal([agent.AgentId.Value], otherTenant);
        Assert.Empty(quota);
    }

    [Fact]
    public async Task A_weekly_job_is_stale_only_after_a_missed_run_and_a_new_success_resolves_it()
    {
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [WeeklySchedule()]);
        await SucceedAsync(agent, job, Now.AddDays(-3));
        Assert.Equal(0, await SweepAsync());

        _world.Clock.Advance(TimeSpan.FromDays(5));
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());

        await SucceedAsync(agent, job, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await SweepAsync());

        var events = await _world.EventsAsync(agent.TenantId);
        Assert.Equal([NotificationPhase.Raised, NotificationPhase.Recovered], events.Select(e => e.Phase));
        Assert.True(long.Parse(events[0].Facts["hours"]) >= 168);
    }

    [Fact]
    public async Task A_weekday_schedule_stays_fresh_over_the_weekend_and_turns_stale_after_the_first_due_run()
    {
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [WeekdaySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now);

        _world.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(0, await SweepAsync());
        _world.Clock.Advance(TimeSpan.FromHours(24).Add(TimeSpan.FromMinutes(35)));
        Assert.Equal(1, await SweepAsync());

        Assert.Single(await _world.EventsAsync(agent.TenantId));
    }

    [Fact]
    public async Task A_daily_job_with_a_queued_or_running_run_is_not_called_stale()
    {
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [DailySchedule(Now.AddDays(-30))]);
        await SucceedAsync(agent, job, Now.AddDays(-2));
        var store = Kit.Store();
        await Kit.StartRunAsync(store, job, "today", Now);
        Assert.Equal(0, await SweepAsync());

        var claim = await ClaimAsync(store, agent, Now);
        await StartAttemptAsync(store, claim!, Now);
        _world.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(0, await SweepAsync());
        Assert.Empty(await _world.EventsAsync(agent.TenantId));
    }

    [Fact]
    public async Task A_manual_job_is_never_called_stale_and_a_scheduled_job_that_never_succeeded_is_after_its_first_due_run()
    {
        var (manualAgent, _) = await AgentWithJobAsync([NotificationEventTypes.BackupStale]);
        var (oldAgent, _) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [DailySchedule(Now.AddDays(-30))], Now.AddDays(-3));
        var (newAgent, _) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [DailySchedule(Now.AddDays(-30))], Now.AddHours(-1));

        Assert.Equal(1, await SweepAsync());
        Assert.Empty(await _world.EventsAsync(manualAgent.TenantId));
        Assert.Empty(await _world.EventsAsync(newAgent.TenantId));
        var events = await _world.EventsAsync(oldAgent.TenantId);
        Assert.Equal([NotificationPhase.Raised], events.Select(e => e.Phase));
        Assert.True(long.Parse(events[0].Facts["hours"]) >= 72);
    }

    [Fact]
    public async Task A_disabled_job_is_never_called_stale()
    {
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupStale], [WeeklySchedule()]);
        await SucceedAsync(agent, job, Now.AddDays(-8));
        await using (var context = _database.CreatePlatformContext())
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE backup_jobs SET \"Enabled\" = false WHERE \"Id\" = {job.Id}");

        Assert.Equal(0, await SweepAsync());
    }

    [Fact]
    public async Task A_latest_backup_that_lost_its_verified_copies_is_reported_until_they_are_back()
    {
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.ReplicaDegraded]);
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
            await _world.EnableAsync(agent.TenantId, [NotificationEventTypes.QuotaCritical]);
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
        await _world.EnableAsync(agent.TenantId, [NotificationEventTypes.QuotaCritical]);
        var store = quota.RunStore();
        var job = await quota.JobAsync(agent);
        var central = new[] { new ReplicaSpec("central", "default") };

        async Task<List<string>> StatesAsync() => [.. (await _world.EventsAsync(agent.TenantId)).Where(e => e.Phase == NotificationPhase.Raised).Select(e => e.Facts["state"])];

        await quota.PublishAsync(store, agent, job, 7_900_000_000, central, Now);
        Assert.Equal(0, await SweepAsync());
        await quota.PublishAsync(store, agent, job, 100_000_000, central, Now);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal(0, await SweepAsync());
        Assert.Equal(["warning"], await StatesAsync());
        await quota.PublishAsync(store, agent, job, 1_000_000_000, central, Now);
        Assert.Equal(1, await SweepAsync());
        await quota.PublishAsync(store, agent, job, 1_000_000_000, central, Now);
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
        var policy = await quota.CreatePolicyAsync(QuotaAccountingMode.LogicalArtifactBytes, QuotaScopeRule.All, warning: 50, critical: 70);
        var agent = await quota.AgentAsync(limitBytes: 10 * QuotaWorld.Gb, policyKey: policy.Key);
        await _world.AddEmailAsync(agent.TenantId);
        await _world.EnableAsync(agent.TenantId, [NotificationEventTypes.QuotaCritical]);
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
    public async Task Only_the_event_types_the_policy_lists_are_looked_for()
    {
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.AgentOffline]);
        await FailRunAsync(agent, job, Now.AddMinutes(1));
        _world.Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(0, await SweepAsync());
        Assert.Empty(await _world.EventsAsync(agent.TenantId));
    }

    [Fact]
    public async Task Another_tenants_facts_never_become_this_tenants_notifications()
    {
        var (agentA, jobA) = await AgentWithJobAsync([NotificationEventTypes.BackupFailed]);
        var (agentB, _) = await AgentWithJobAsync([NotificationEventTypes.BackupFailed]);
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
        var (agent, job) = await AgentWithJobAsync([NotificationEventTypes.BackupFailed]);
        var channel = (await _world.Admin().ListChannelsAsync(agent.TenantId, default))!.Single();
        await _world.Admin().SetEnabledAsync(agent.TenantId, channel.Id, false, _world.Actor, default);
        await FailRunAsync(agent, job, Now.AddMinutes(1));
        _world.Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(0, await SweepAsync());
        await _world.Admin().SetEnabledAsync(agent.TenantId, channel.Id, true, _world.Actor, default);
        Assert.Equal(1, await SweepAsync());
        await _world.Admin().UpdatePolicyAsync(agent.TenantId, new PolicyCommand(false, ["backup_failed"], "warning", ["email"], true, 15, 24, 30), _world.Actor, default);
        await FailRunAsync(agent, job, Now.AddMinutes(1));
        Assert.Equal(0, await SweepAsync());
    }
}
