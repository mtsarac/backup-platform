using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Domain.Audit;

namespace BackupPlatform.IntegrationTests;

/// <summary>Disabling a backup job: its queued runs are cancelled and its failed runs are not retried; a run already executing on the agent finishes.</summary>
public sealed class BackupJobDisableApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset Start = new(2026, 10, 5, 8, 30, 0, TimeSpan.Zero);

    private static string StatusOf(JsonElement run) => run.GetProperty("status").GetString()!;

    private static async Task DisableAsync(BackupApiScenario scenario, Guid jobId)
    {
        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + $"/backup-jobs/{jobId}/disable");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task EnableAsync(BackupApiScenario scenario, Guid jobId)
    {
        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + $"/backup-jobs/{jobId}/enable");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DisablingCancelsQueuedAndRetryPendingRunsKeepsTheirHistoryAndNeverDispatchesThem()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));
        var job = await scenario.CreateJobAsync();
        var retryRun = await scenario.StartRunAsync(job);
        await scenario.FailNextAsync("DatabaseUnavailable");
        Assert.Equal("RetryPending", StatusOf(await scenario.RunAsync(retryRun)));
        var queuedJob = await scenario.CreateJobAsync();
        var queuedRun = await scenario.StartRunAsync(queuedJob);
        var control = await scenario.CreateJobAsync();
        var controlRun = await scenario.StartRunAsync(control);

        await DisableAsync(scenario, job);
        await DisableAsync(scenario, queuedJob);

        var retried = await scenario.RunAsync(retryRun);
        Assert.Equal("Cancelled", StatusOf(retried));
        Assert.Equal(["Failed"], BackupApiScenario.AttemptsOf(retried).Select(attempt => attempt.GetProperty("status").GetString()));
        var queued = await scenario.RunAsync(queuedRun);
        Assert.Equal("Cancelled", StatusOf(queued));
        Assert.Single(BackupApiScenario.AttemptsOf(queued));
        Assert.Equal("Pending", StatusOf(await scenario.RunAsync(controlRun)));
        scenario.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, await scenario.ScanRetriesAsync());
        Assert.Equal(controlRun, (await scenario.ClaimAsync()).RunId);
        Assert.Null(await scenario.PollAsync());

        await using var context = fixture.CreatePlatformContext();
        var cancelled = await context.AuditEvents.AsNoTracking().Where(e => e.Action == AuditActions.BackupRunCancelRequested && e.TargetId == queuedRun.ToString("D")).ToListAsync();
        Assert.Equal("job_disabled", JsonDocument.Parse(Assert.Single(cancelled).DetailsJson).RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task DisablingThroughTheJobUpdateCancelsQueuedRunsToo()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);

        var body = JsonSerializer.SerializeToNode(BackupApiScenario.JobBody(scenario.Agent.AgentId))!.AsObject();
        body["enabled"] = false;
        using (var update = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body))
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        Assert.Equal("Cancelled", StatusOf(await scenario.RunAsync(run)));
        Assert.Null(await scenario.PollAsync());
    }

    [Fact]
    public async Task AFailedRunOfADisabledJobIsNotRetriedByHandUntilTheJobIsEnabledAgain()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        await scenario.FailNextAsync("SqlBackupFailed");
        Assert.Equal("Failed", StatusOf(await scenario.RunAsync(run)));
        await DisableAsync(scenario, job);

        using (var refused = await scenario.RetryRawAsync(run))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("job_disabled", AgentWorld.ReadJson(refused).GetProperty("reason").GetString());
        }
        Assert.Equal("Failed", StatusOf(await scenario.RunAsync(run)));
        Assert.Null(await scenario.PollAsync());

        await EnableAsync(scenario, job);
        using var allowed = await scenario.RetryRawAsync(run);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task ARunAlreadyExecutingFinishesAfterTheJobIsDisabledAndItsFailureIsNotRetried()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));
        var succeedingJob = await scenario.CreateJobAsync();
        var succeedingRun = await scenario.StartRunAsync(succeedingJob);
        var succeeding = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(succeeding);
        await DisableAsync(scenario, succeedingJob);
        Assert.Equal("Running", StatusOf(await scenario.RunAsync(succeedingRun)));
        using (var completed = await scenario.CompleteRawAsync(succeeding, scenario.SuccessRequest(succeeding)))
            Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        Assert.Equal("Succeeded", StatusOf(await scenario.RunAsync(succeedingRun)));

        var failingJob = await scenario.CreateJobAsync();
        var failingRun = await scenario.StartRunAsync(failingJob);
        var failing = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(failing);
        await DisableAsync(scenario, failingJob);
        using (var failure = await scenario.FailRawAsync(failing, "DatabaseUnavailable"))
            Assert.Equal(HttpStatusCode.NoContent, failure.StatusCode);

        var after = await scenario.RunAsync(failingRun);
        Assert.Equal("Cancelled", StatusOf(after));
        Assert.Equal(["Failed"], BackupApiScenario.AttemptsOf(after).Select(attempt => attempt.GetProperty("status").GetString()));
        scenario.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, await scenario.ScanRetriesAsync());
        Assert.Null(await scenario.PollAsync());
    }

    [Fact]
    public async Task ReEnablingAJobDispatchesNewRunsAgain()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture, clock: new MutableClock(Start));
        var job = await scenario.CreateJobAsync();
        await DisableAsync(scenario, job);
        await EnableAsync(scenario, job);

        var run = await scenario.StartRunAsync(job);

        Assert.Equal(run, (await scenario.ClaimAsync()).RunId);
    }
}
