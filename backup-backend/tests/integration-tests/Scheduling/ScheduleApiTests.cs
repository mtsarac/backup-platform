using System.Net;
using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class ScheduleApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset Start = new(2026, 10, 5, 8, 30, 0, TimeSpan.Zero);

    private static BackupExecutionConfiguration Configuration(string engine = "mssql") => engine switch
    {
        "postgres" => new BackupExecutionConfiguration { Engine = "postgres", Database = "app", Host = "pg-server", IntegratedSecurity = false, DatabaseLogin = new("pg", "pg-password"), Destinations = BackupTestDestinations.LocalBackend, EncryptionPolicy = "Off", CopyOnly = false },
        "file-system" => new BackupExecutionConfiguration { Engine = "file-system", Database = "files", Host = "localhost", IntegratedSecurity = true, Files = new BackupFileSelection(), Destinations = BackupTestDestinations.LocalBackend, EncryptionPolicy = "Off" },
        _ => new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = BackupTestDestinations.LocalBackend, EncryptionPolicy = "Off" }
    };

    private static object Entry(string backupType, string? cron = null, string? zone = null, double? grace = null, bool? enabled = null) =>
        new { backupType, schedule = new { enabled, cronExpression = cron, timeZone = zone, missedRunGraceSeconds = grace } };

    private static object Plan(params object[] entries) => new { entries };
    private static object ConfirmedPlan(params object[] entries) => new { entries, confirmNextFullIsAnchor = true };

    private static object Body(Guid agentId, object? plan, string? overlap = null, string engine = "mssql") => new
    {
        name = "Scheduled full backup",
        agentId,
        configuration = Configuration(engine),
        overlapPolicy = overlap,
        plan
    };

    private static object DefaultPlan(string cron = "0 3 * * *", string zone = "Europe/Istanbul", double grace = 5400, bool? enabled = null) =>
        Plan(Entry(BackupTypes.Full, cron, zone, grace, enabled));

    private async Task<(BackupApiScenario Scenario, Guid JobId, JsonElement Job)> CreateAsync(object? plan = null, string? overlap = null, MutableClock? clock = null, string engine = "mssql")
    {
        var scenario = await BackupApiScenario.CreateAsync(fixture, clock: clock ?? new MutableClock(Start));
        using var response = await scenario.CreateJobRawAsync(Body(scenario.Agent.AgentId, plan ?? DefaultPlan(), overlap, engine));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var job = AgentWorld.ReadJson(response);
        return (scenario, job.GetProperty("id").GetGuid(), job);
    }

    private static JsonElement Full(JsonElement job) => job.GetProperty("plan").GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("backupType").GetString() == BackupTypes.Full);

    [Fact]
    public async Task ACreatedJobShowsItsPlanWithTheNextOccurrenceInUtcAndNoSchedulerInternals()
    {
        var (scenario, jobId, created) = await CreateAsync(DefaultPlan(), "Queue");
        await using var scope = scenario;

        var schedule = Full(created).GetProperty("schedule");
        Assert.True(schedule.GetProperty("enabled").GetBoolean());
        Assert.Equal("0 3 * * *", schedule.GetProperty("cronExpression").GetString());
        Assert.Equal("Europe/Istanbul", schedule.GetProperty("timeZone").GetString());
        Assert.Equal(5400, schedule.GetProperty("missedRunGraceSeconds").GetDouble());
        Assert.Equal("Queue", created.GetProperty("overlapPolicy").GetString());
        Assert.Equal(new DateTimeOffset(2026, 10, 6, 0, 0, 0, TimeSpan.Zero), schedule.GetProperty("nextOccurrenceAt").GetDateTimeOffset());
        Assert.False(created.TryGetProperty("backupType", out _));
        Assert.False(created.TryGetProperty("schedule", out _));

        using var read = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}");
        var text = await read.Content.ReadAsStringAsync();
        Assert.Equal(created.GetProperty("plan").GetRawText(), JsonDocument.Parse(text).RootElement.GetProperty("plan").GetRawText());
        foreach (var internalName in new[] { "quartz", "trigger", "fingerprint", "qrtz", "triggerId", "jobKey" })
            Assert.DoesNotContain(internalName, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AJobWithoutAPlanGetsADisabledFullEntry()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));
        using var response = await scenario.CreateJobRawAsync(BackupApiScenario.JobBody(scenario.Agent.AgentId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var job = AgentWorld.ReadJson(response);
        var full = Full(job);
        Assert.False(full.GetProperty("schedule").GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, full.GetProperty("schedule").GetProperty("nextOccurrenceAt").ValueKind);
    }

    [Fact]
    public async Task OmittedScheduleMembersTakeDefaultsAndAJobOverlapMayBeSetOnTheJob()
    {
        var (scenario, _, created) = await CreateAsync(Plan(Entry(BackupTypes.Full, cron: "*/20 * * * *", zone: "UTC")), "Queue");
        await using var _ = scenario;

        var schedule = Full(created).GetProperty("schedule");
        Assert.True(schedule.GetProperty("enabled").GetBoolean());
        Assert.Equal(1800, schedule.GetProperty("missedRunGraceSeconds").GetDouble());
        Assert.Equal("Queue", created.GetProperty("overlapPolicy").GetString());
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 8, 40, 0, TimeSpan.Zero), schedule.GetProperty("nextOccurrenceAt").GetDateTimeOffset());
    }

    [Theory]
    [InlineData("not a cron", "UTC", 1800, "cronExpression", "invalid_cron")]
    [InlineData("*/5 * * * * *", "UTC", 1800, "cronExpression", "invalid_cron")]
    [InlineData("60 * * * *", "UTC", 1800, "cronExpression", "invalid_cron")]
    [InlineData("", "UTC", 1800, "cronExpression", "invalid_cron")]
    [InlineData("0 3 * * *", "Mars/Base", 1800, "timeZone", "invalid_time_zone")]
    [InlineData("0 3 * * *", "Turkey Standard Time", 1800, "timeZone", "invalid_time_zone")]
    [InlineData("0 3 * * *", "", 1800, "timeZone", "invalid_time_zone")]
    [InlineData("0 3 * * *", "UTC", 10, "missedRunGraceSeconds", "invalid_grace")]
    [InlineData("0 3 * * *", "UTC", 700000, "missedRunGraceSeconds", "invalid_grace")]
    public async Task AnInvalidScheduleOnCreateIsRejectedWithAMachineReadableErrorAndNoJobIsSaved(string cron, string zone, double grace, string field, string code)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));

        using var response = await scenario.CreateJobRawAsync(Body(scenario.Agent.AgentId, DefaultPlan(cron, zone, grace)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = AgentWorld.ReadJson(response);
        Assert.Equal("invalid_schedule", error.GetProperty("error").GetString());
        Assert.Equal(field, error.GetProperty("field").GetString());
        Assert.Equal(code, error.GetProperty("code").GetString());
        var message = error.GetProperty("message").GetString()!;
        Assert.NotEmpty(message);
        Assert.DoesNotContain("Cronos", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exception", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" at ", message);
        await using var context = fixture.CreatePlatformContext();
        Assert.Empty(context.BackupJobs.Where(job => job.TenantId == scenario.Setup.Tenant.Id));
    }

    [Fact]
    public async Task AnInvalidScheduleOnUpdateIsRejectedAndTheStoredPlanIsUntouched()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan", Plan(Entry(BackupTypes.Full, "nonsense", "UTC")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_cron", AgentWorld.ReadJson(response).GetProperty("code").GetString());
        using var read = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}");
        Assert.Equal("0 3 * * *", Full(AgentWorld.ReadJson(read)).GetProperty("schedule").GetProperty("cronExpression").GetString());
    }

    [Fact]
    public async Task UpdatingThePlanChangesWhatIsReadAndLeavesRunHistoryAlone()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;
        var manual = await scenario.StartRunAsync(jobId, "history");
        var before = await scenario.RunAsync(manual);

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan",
            Plan(Entry(BackupTypes.Full, "*/30 * * * *", "America/New_York", 900)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var schedule = Full(AgentWorld.ReadJson(response)).GetProperty("schedule");
        Assert.Equal(("*/30 * * * *", "America/New_York", 900d), (schedule.GetProperty("cronExpression").GetString(), schedule.GetProperty("timeZone").GetString(),
            schedule.GetProperty("missedRunGraceSeconds").GetDouble()));
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 9, 0, 0, TimeSpan.Zero), schedule.GetProperty("nextOccurrenceAt").GetDateTimeOffset());
        var after = await scenario.RunAsync(manual);
        Assert.Equal(before.GetRawText(), after.GetRawText());
    }

    [Fact]
    public async Task AFullEntryIsMandatoryAndThePlanCannotBeRemoved()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;

        using var empty = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan", Plan());
        using var typed = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan", Plan(Entry(BackupTypes.Differential)));

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal("full_entry_required", AgentWorld.ReadJson(empty).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, typed.StatusCode);
        Assert.Equal("full_entry_required", AgentWorld.ReadJson(typed).GetProperty("code").GetString());
    }

    [Fact]
    public async Task AChainPlanRejectsADisabledFullSchedule()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;

        using var updated = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan",
            ConfirmedPlan(Entry(BackupTypes.Full, enabled: false), Entry(BackupTypes.Differential, enabled: true)));
        Assert.Equal(HttpStatusCode.BadRequest, updated.StatusCode);
        Assert.Equal("full_schedule_required", AgentWorld.ReadJson(updated).GetProperty("code").GetString());

        using var created = await scenario.CreateJobRawAsync(Body(scenario.Agent.AgentId,
            ConfirmedPlan(Entry(BackupTypes.Full, enabled: false), Entry(BackupTypes.TransactionLog, enabled: true))));
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
        Assert.Equal("full_schedule_required", AgentWorld.ReadJson(created).GetProperty("code").GetString());
    }

    [Fact]
    public async Task AJobIsCreatedAndReadBackWithAFullEntryAndDisabledTypedEntriesWhoseValuesSurviveADisableAndReEnableRoundTrip()
    {
        var (scenario, jobId, created) = await CreateAsync(Plan(
            Entry(BackupTypes.Full, "0 2 * * *", "Europe/Istanbul", 1800),
            Entry(BackupTypes.Differential, "0 */6 * * *", "Europe/Istanbul", 900, enabled: false),
            Entry(BackupTypes.TransactionLog, "*/15 * * * *", "Europe/Istanbul", 300, enabled: false)));
        await using var _ = scenario;

        var entries = created.GetProperty("plan").GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal([BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog], entries.Select(entry => entry.GetProperty("backupType").GetString()));
        Assert.Equal([true, false, false], entries.Select(entry => entry.GetProperty("schedule").GetProperty("enabled").GetBoolean()));

        using var enabled = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan",
            ConfirmedPlan(Entry(BackupTypes.Full), Entry(BackupTypes.Differential, enabled: true)));
        var differential = AgentWorld.ReadJson(enabled).GetProperty("plan").GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("backupType").GetString() == BackupTypes.Differential);
        Assert.True(differential.GetProperty("schedule").GetProperty("enabled").GetBoolean());
        Assert.Equal(("0 */6 * * *", "Europe/Istanbul", 900d), (differential.GetProperty("schedule").GetProperty("cronExpression").GetString(),
            differential.GetProperty("schedule").GetProperty("timeZone").GetString(), differential.GetProperty("schedule").GetProperty("missedRunGraceSeconds").GetDouble()));

        using var disabled = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan",
            Plan(Entry(BackupTypes.Full), Entry(BackupTypes.Differential, enabled: false)));
        var again = AgentWorld.ReadJson(disabled).GetProperty("plan").GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("backupType").GetString() == BackupTypes.Differential);
        Assert.False(again.GetProperty("schedule").GetProperty("enabled").GetBoolean());
        Assert.Equal("0 */6 * * *", again.GetProperty("schedule").GetProperty("cronExpression").GetString());
        Assert.Equal("Europe/Istanbul", again.GetProperty("schedule").GetProperty("timeZone").GetString());
        Assert.Equal(900d, again.GetProperty("schedule").GetProperty("missedRunGraceSeconds").GetDouble());
    }

    [Fact]
    public async Task DuplicateEntriesForOneBackupTypeAreRejected()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan",
            Plan(Entry(BackupTypes.Full), Entry(BackupTypes.Full, "0 4 * * *")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("duplicate_entry", AgentWorld.ReadJson(response).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("file-system")]
    public async Task AFileOrPostgreSqlJobIsNeverOfferedATypedEntry(string engine)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));

        using var response = await scenario.CreateJobRawAsync(Body(scenario.Agent.AgentId, Plan(Entry(BackupTypes.Full), Entry(BackupTypes.Differential, enabled: false)), engine: engine));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = AgentWorld.ReadJson(response);
        Assert.True(error.GetProperty("code").GetString() == "typed_entry_unsupported", error.GetRawText());
    }

    [Fact]
    public async Task DisablingAJobStopsEverythingAndEnablingResumesAtTheNextFutureOccurrence()
    {
        var clock = new MutableClock(Start);
        var (scenario, jobId, _) = await CreateAsync(DefaultPlan("0 * * * *", "UTC", 600), "Queue", clock);
        await using var _ = scenario;

        using var disabled = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + $"/backup-jobs/{jobId}/disable");
        var off = AgentWorld.ReadJson(disabled);
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Full(off).GetProperty("schedule").GetProperty("nextOccurrenceAt").ValueKind);
        using var manual = await scenario.StartRawAsync(jobId, "while-disabled");
        Assert.Equal(HttpStatusCode.NotFound, manual.StatusCode);

        clock.Advance(TimeSpan.FromHours(5));
        using var enabled = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + $"/backup-jobs/{jobId}/enable");
        var on = AgentWorld.ReadJson(enabled);
        Assert.True(on.GetProperty("enabled").GetBoolean());
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.Zero), Full(on).GetProperty("schedule").GetProperty("nextOccurrenceAt").GetDateTimeOffset());
        Assert.NotEqual(Guid.Empty, await scenario.StartRunAsync(jobId, "after-enable"));
    }

    [Fact]
    public async Task AScheduleSwitchedOffReportsNoNextOccurrenceButKeepsItsSettings()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;

        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan", DefaultPlan(enabled: false));

        var schedule = Full(AgentWorld.ReadJson(response)).GetProperty("schedule");
        Assert.False(schedule.GetProperty("enabled").GetBoolean());
        Assert.Equal("0 3 * * *", schedule.GetProperty("cronExpression").GetString());
        Assert.Equal(JsonValueKind.Null, schedule.GetProperty("nextOccurrenceAt").ValueKind);
    }

    [Fact]
    public async Task NonMembersCannotReadOrChangeThePlan()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;
        var nonMember = await scenario.SessionAsync(member: false);
        var root = scenario.Root + $"/backup-jobs/{jobId}";

        using var read = await nonMember.GetAsync(root);
        using var history = await nonMember.GetAsync(root + "/schedule/occurrences");
        using var put = await nonMember.SendAsync(HttpMethod.Put, root + "/plan", DefaultPlan("5 * * * *"));
        using var enable = await nonMember.SendAsync(HttpMethod.Post, root + "/enable");
        using var disable = await nonMember.SendAsync(HttpMethod.Post, root + "/disable");

        Assert.All(new[] { read, history, put, enable, disable }, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        using var after = await scenario.Admin.GetAsync(root);
        Assert.Equal("0 3 * * *", Full(AgentWorld.ReadJson(after)).GetProperty("schedule").GetProperty("cronExpression").GetString());
    }

    [Fact]
    public async Task AnotherTenantCannotSeeOrChangeThePlanAndAnonymousCallersAreRefused()
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;
        var other = await scenario.World.CreateTenantAsync();
        var foreign = $"/api/tenants/{other.Tenant.Id.Value}/backup-jobs/{jobId}";

        using var read = await other.Admin.GetAsync(foreign);
        using var history = await other.Admin.GetAsync(foreign + "/schedule/occurrences");
        using var put = await other.Admin.SendAsync(HttpMethod.Put, foreign + "/plan", DefaultPlan("5 * * * *"));
        using var disable = await other.Admin.SendAsync(HttpMethod.Post, foreign + "/disable");
        using var anonymous = await scenario.World.Anonymous.GetAsync(scenario.Root + $"/backup-jobs/{jobId}/schedule/occurrences");

        Assert.All(new[] { read, history, put, disable }, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var mine = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}");
        Assert.True(AgentWorld.ReadJson(mine).GetProperty("enabled").GetBoolean());
        Assert.Equal("0 3 * * *", Full(AgentWorld.ReadJson(mine)).GetProperty("schedule").GetProperty("cronExpression").GetString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-1)]
    public async Task OccurrenceHistoryRejectsAnOutOfRangeLimit(int limit)
    {
        var (scenario, jobId, _) = await CreateAsync();
        await using var _ = scenario;

        using var response = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}/schedule/occurrences?limit={limit}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }


    private static async Task<BackupScheduleEvaluation> EvaluateAsync(BackupApiScenario scenario, Guid jobId)
    {
        await using var scope = scenario.World.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BackupScheduleService>().EvaluateAsync(scenario.Setup.Tenant.Id, jobId, default);
    }

    [Fact]
    public async Task AScheduledRunIsVisibleAsSuchWithItsOccurrenceDelayAndAttemptTriggersAndEveryMissIsExplained()
    {
        var clock = new MutableClock(Start);
        var (scenario, jobId, _) = await CreateAsync(DefaultPlan("0 * * * *", "UTC", 7200), "Queue", clock);
        await using var _ = scenario;
        clock.Advance(TimeSpan.FromHours(3) + TimeSpan.FromMinutes(5));
        using (var poll = await scenario.World.PollAsync(scenario.Agent)) Assert.Equal(HttpStatusCode.OK, poll.StatusCode);

        var evaluation = await EvaluateAsync(scenario, jobId);

        var runId = evaluation.CreatedRunId!.Value;
        var run = await scenario.RunAsync(runId);
        Assert.Equal("Scheduled", run.GetProperty("triggerType").GetString());
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 11, 0, 0, TimeSpan.Zero), run.GetProperty("scheduledFor").GetDateTimeOffset());
        Assert.Equal(35 * 60, run.GetProperty("scheduleDelaySeconds").GetDouble());
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 13, 0, 0, TimeSpan.Zero), run.GetProperty("claimDeadline").GetDateTimeOffset());
        Assert.Equal("Scheduled", Assert.Single(BackupApiScenario.AttemptsOf(run)).GetProperty("trigger").GetString());

        using var history = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}/schedule/occurrences");
        var occurrences = AgentWorld.ReadJson(history).EnumerateArray().ToList();
        Assert.Equal(["RunCreated", "MissedSuperseded", "MissedGraceExpired"], occurrences.Select(o => o.GetProperty("outcome").GetString()));
        var created = occurrences[0];
        Assert.Equal(runId, created.GetProperty("runId").GetGuid());
        Assert.Equal("run_created", created.GetProperty("reason").GetString());
        Assert.Equal(35 * 60, created.GetProperty("delaySeconds").GetDouble());
        var superseded = occurrences.First(o => o.GetProperty("outcome").GetString() == "MissedSuperseded");
        Assert.Equal("superseded_by_later_occurrence", superseded.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, superseded.GetProperty("runId").ValueKind);

        var claim = await scenario.FailNextAsync("DatabaseUnavailable");
        Assert.Equal(runId, claim.RunId);
        clock.Advance(TimeSpan.FromMinutes(10));
        await scenario.ScanRetriesAsync();
        var retried = await scenario.RunAsync(runId);
        var attempts = BackupApiScenario.AttemptsOf(retried);
        Assert.Equal(["Scheduled", "AutomaticRetry"], attempts.Select(a => a.GetProperty("trigger").GetString()));
        Assert.Equal("Scheduled", retried.GetProperty("triggerType").GetString());
        Assert.Equal(1, await CountRunsAsync(scenario, jobId));
    }

    [Fact]
    public async Task ASkippedOverlapIsVisibleAndNamesTheRunThatBlockedIt()
    {
        var clock = new MutableClock(Start);
        var (scenario, jobId, _) = await CreateAsync(DefaultPlan("0 * * * *", "UTC", 1800), "Skip", clock);
        await using var _ = scenario;
        var blocking = await scenario.StartRunAsync(jobId, "long-running");
        clock.Advance(TimeSpan.FromMinutes(40));
        using (var poll = await scenario.World.PollAsync(scenario.Agent)) Assert.Equal(HttpStatusCode.OK, poll.StatusCode);

        var evaluation = await EvaluateAsync(scenario, jobId);

        Assert.Null(evaluation.CreatedRunId);
        using var history = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}/schedule/occurrences");
        var skipped = Assert.Single(AgentWorld.ReadJson(history).EnumerateArray());
        Assert.Equal("SkippedOverlap", skipped.GetProperty("outcome").GetString());
        Assert.Equal("active_run", skipped.GetProperty("reason").GetString());
        Assert.Equal(blocking, skipped.GetProperty("runId").GetGuid());
        Assert.Equal(1, await CountRunsAsync(scenario, jobId));
    }

    [Fact]
    public async Task FullJobEditRejectsADisabledFullScheduleWithPlanFieldAndAcceptsManualOnlyChainEntries()
    {
        var (scenario, jobId, _) = await CreateAsync(ConfirmedPlan(Entry(BackupTypes.Full), Entry(BackupTypes.Differential)));
        await using var _ = scenario;

        using var invalid = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}",
            Body(scenario.Agent.AgentId, ConfirmedPlan(Entry(BackupTypes.Full, enabled: false), Entry(BackupTypes.Differential, enabled: true))));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var error = AgentWorld.ReadJson(invalid);
        Assert.Equal("full_schedule_required", error.GetProperty("code").GetString());
        Assert.Equal("plan", error.GetProperty("field").GetString());

        using var manual = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}",
            Body(scenario.Agent.AgentId, Plan(Entry(BackupTypes.Full, enabled: false), Entry(BackupTypes.Differential, enabled: false))));
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
    }

    private async Task<int> CountRunsAsync(BackupApiScenario scenario, Guid jobId)
    {
        await using var context = fixture.CreatePlatformContext();
        return context.BackupRuns.Count(run => run.JobId == jobId);
    }
}
