using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using static BackupPlatform.IntegrationTests.Scheduling.ScheduleKit;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class SchedulePlanChangeTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private readonly ScheduleKit _kit = new(fixture);

    private static BackupPlanRequest Request(string cron = "0 * * * *", string zone = "UTC", bool enabled = true, double grace = 1800) =>
        new([new BackupPlanEntryRequest(BackupTypes.Full, new BackupScheduleRequest(enabled, cron, zone, grace))]);

    private static BackupScheduleView Full(BackupJobView view) => view.Plan!.Entries.Single(entry => entry.BackupType == BackupTypes.Full).Schedule;

    [Fact]
    public async Task ChangingTheScheduleShowsTheNextOccurrenceInTheJobsZone()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent, scheduleEnabled: false);
        var service = _kit.Service(new MutableClock(H(1, 20)));

        var view = await service.ChangePlanAsync(job.TenantId, job.Id, Request("0 6 * * *", "Europe/Istanbul"), default);

        Assert.Equal(new DateTimeOffset(2026, 10, 5, 3, 0, 0, TimeSpan.Zero), Full(view!).NextOccurrenceAt);
        Assert.Equal(job.Id, view!.Id);
    }

    [Fact]
    public async Task ReEnablingAJobShowsAFutureOccurrenceOnly()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var clock = new MutableClock(H(1, 20));
        var service = _kit.Service(clock);

        var disabled = await service.SetEnabledAsync(job.TenantId, job.Id, false, default);
        Assert.False(disabled!.Enabled);
        Assert.Null(Full(disabled).NextOccurrenceAt);

        clock.Advance(TimeSpan.FromHours(4));
        var enabled = await service.SetEnabledAsync(job.TenantId, job.Id, true, default);
        Assert.True(enabled!.Enabled);
        Assert.Equal(H(6), Full(enabled).NextOccurrenceAt);
    }

    [Fact]
    public async Task TheFullEntryCanBeDisabledButNotRemoved()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var service = _kit.Service(new MutableClock(H(1, 20)));

        var disabled = await service.ChangePlanAsync(job.TenantId, job.Id, Request(enabled: false), default);
        Assert.False(Full(disabled!).Enabled);

        var enabled = await service.ChangePlanAsync(job.TenantId, job.Id, Request(enabled: true), default);
        Assert.True(Full(enabled!).Enabled);

        var rejected = await Assert.ThrowsAsync<InvalidBackupScheduleException>(() =>
            service.ChangePlanAsync(job.TenantId, job.Id, new BackupPlanRequest([]), default));
        Assert.Equal(("plan", "full_entry_required"), (rejected.Field, rejected.Code));
    }

    [Fact]
    public async Task APastRunHistoryIsUntouchedByAScheduleEditOrDisable()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        await _kit.SeenAsync(agent, H(1, 1));
        var job = await _kit.AddJobAsync(agent);
        var clock = new MutableClock(H(1, 1));
        var service = _kit.Service(clock);
        var created = await service.EvaluateAsync(job.TenantId, job.Id, default);
        var before = await _kit.RunAsync(job, created.CreatedRunId!.Value);

        await service.ChangePlanAsync(job.TenantId, job.Id, Request("15 3 * * *", "America/New_York", grace: 600), default);
        await service.ChangePlanAsync(job.TenantId, job.Id, Request(enabled: false), default);

        var after = await _kit.RunAsync(job, before.Id);
        Assert.Equal((before.TriggerType, before.ScheduledOccurrence, before.ClaimDeadline, before.OverlapPolicy, before.CreatedAt),
            (after.TriggerType, after.ScheduledOccurrence, after.ClaimDeadline, after.OverlapPolicy, after.CreatedAt));
        Assert.Equal(before.Configuration, after.Configuration);
        Assert.Equal(BackupOverlapPolicy.Skip, after.OverlapPolicy);
        Assert.Single(await _kit.OccurrencesAsync(job));
    }

    [Fact]
    public async Task TheNextSweepReadsTheChangedPlanAndDropsTheOldOccurrence()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        await _kit.SeenAsync(agent, H(1, 6));
        var job = await _kit.AddJobAsync(agent);
        var clock = new MutableClock(H(1, 5));
        var service = _kit.Service(clock);
        await service.ChangePlanAsync(job.TenantId, job.Id, Request("30 * * * *"), default);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty((await service.SweepAsync(default)).Errors);
        Assert.Empty(await _kit.RunsOfAsync(job));
        Assert.Empty(await _kit.OccurrencesAsync(job));

        await _kit.SeenAsync(agent, H(1, 31));
        clock.Advance(TimeSpan.FromMinutes(25));
        Assert.Empty((await service.SweepAsync(default)).Errors);
        Assert.Equal(H(1, 30), Assert.Single(await _kit.RunsOfAsync(job)).ScheduledOccurrence);
    }

    [Fact]
    public async Task CreatingAScheduledRunNotifiesItsAgent()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        await _kit.SeenAsync(agent, H(1, 1));
        var job = await _kit.AddJobAsync(agent);
        var signal = new RecordingSignal();
        var service = _kit.Service(new MutableClock(H(1, 1)), signal);

        var result = await service.EvaluateAsync(job.TenantId, job.Id, default);

        Assert.NotNull(result.CreatedRunId);
        Assert.Equal(agent.AgentId, Assert.Single(signal.Hints));
    }

    [Fact]
    public async Task AnotherTenantsJobIsInvisibleToScheduleChanges()
    {
        var owner = await _kit.Runs.AddAgentAsync();
        var stranger = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(owner);
        var service = _kit.Service(new MutableClock(H(1, 1)));

        Assert.Null(await service.ChangePlanAsync(stranger.TenantId, job.Id, Request("5 * * * *"), default));
        Assert.Null(await service.SetEnabledAsync(stranger.TenantId, job.Id, false, default));
        var untouched = await _kit.JobAsync(job);
        Assert.True(untouched.Enabled);
        Assert.Equal("0 * * * *", untouched.FullEntry.Schedule.CronExpression);
    }


    [Theory]
    [InlineData("nonsense", "UTC", 1800, "cronExpression", "invalid_cron")]
    [InlineData("0 * * * *", "Nowhere/Land", 1800, "timeZone", "invalid_time_zone")]
    [InlineData("0 * * * *", "UTC", 5, "missedRunGraceSeconds", "invalid_grace")]
    [InlineData("0 * * * *", "UTC", double.NaN, "missedRunGraceSeconds", "invalid_grace")]
    [InlineData("0 * * * *", "UTC", double.PositiveInfinity, "missedRunGraceSeconds", "invalid_grace")]
    public async Task AnInvalidScheduleIsRejectedBeforeAnythingIsSavedAndLeavesTheJobAsItWas(string cron, string zone, double grace, string field, string code)
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);
        var service = _kit.Service(new MutableClock(H(1, 1)));

        var rejected = await Assert.ThrowsAsync<InvalidBackupScheduleException>(() =>
            service.ChangePlanAsync(job.TenantId, job.Id, Request(cron, zone, grace: grace), default));

        Assert.Equal((field, code), (rejected.Field, rejected.Code));
        var after = await _kit.JobAsync(job);
        Assert.Equal("0 * * * *", after.FullEntry.Schedule.CronExpression);
    }

    [Fact]
    public async Task OmittedScheduleMembersKeepTheSavedGraceAndANewEntryTakesTheDefault()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent, scheduleEnabled: false);
        var options = new BackupSchedulingOptions { DefaultMissedRunGrace = TimeSpan.FromMinutes(45) };
        var service = _kit.Service(new MutableClock(H(1, 1)), options: options);

        var view = await service.ChangePlanAsync(job.TenantId, job.Id, new BackupPlanRequest([
            new BackupPlanEntryRequest(BackupTypes.Full, new BackupScheduleRequest(CronExpression: "0 2 * * *", TimeZone: "UTC")),
            new BackupPlanEntryRequest(BackupTypes.Differential)]), default);

        var full = Full(view!);
        Assert.True(full.Enabled);
        Assert.Equal(30 * 60, full.MissedRunGraceSeconds);
        var differential = view!.Plan!.Entries.Single(entry => entry.BackupType == BackupTypes.Differential).Schedule;
        Assert.False(differential.Enabled);
        Assert.Equal(45 * 60, differential.MissedRunGraceSeconds);
        Assert.Equal(BackupOverlapPolicy.Skip, view.OverlapPolicy);
    }
}
