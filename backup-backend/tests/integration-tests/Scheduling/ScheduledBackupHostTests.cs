using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using Microsoft.Extensions.DependencyInjection;
using static BackupPlatform.IntegrationTests.Scheduling.ScheduleKit;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class ScheduledBackupHostTests(PostgreSqlFixture database) : IClassFixture<PostgreSqlFixture>
{
    private static readonly Dictionary<string, string?> Quick = new()
    {
        ["Backups:Scheduling:Enabled"] = "true",
        ["Backups:Scheduling:ReconcileInterval"] = "00:00:01"
    };

    [Fact]
    public async Task TheHostedSweepCreatesExactlyOneScheduledRun()
    {
        var clock = new MutableClock(H(0, 59, 59));
        await using var scenario = await BackupApiScenario.CreateAsync(database, Quick, clock);
        var job = await CreateQuickJobAsync(scenario);
        var jobId = job.GetProperty("id").GetGuid();
        Assert.Equal("UTC", job.GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("timeZone").GetString());
        Assert.Equal(0, await RunCountAsync(jobId));
        clock.Advance(TimeSpan.FromSeconds(2));

        var runs = await WaitAsync(async () =>
        {
            using var response = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{jobId}/runs");
            var list = AgentWorld.ReadJson(response).GetProperty("items").EnumerateArray().ToList();
            return list.Count == 0 ? null : list;
        });
        var run = Assert.Single(runs);
        Assert.Equal("Scheduled", run.GetProperty("triggerType").GetString());
        Assert.Equal("Pending", run.GetProperty("status").GetString());
    }

    private static async Task<JsonElement> CreateQuickJobAsync(BackupApiScenario scenario)
    {
        using var poll = await scenario.World.PollAsync(scenario.Agent);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        var body = new
        {
            name = "Scheduled",
            agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = BackupTestDestinations.LocalAgent, EncryptionPolicy = "Off" },
            overlapPolicy = "Queue",
            plan = new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "0 * * * *", timeZone = "UTC", missedRunGraceSeconds = 60 } } } }
        };
        using var created = await scenario.CreateJobRawAsync(body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return AgentWorld.ReadJson(created);
    }

    private static async Task<IReadOnlyList<BackupPlatform.Domain.Backups.BackupRun>> RunsAsync(BackupApiScenario scenario, Guid jobId)
    {
        await using var scope = scenario.World.Factory.Services.CreateAsyncScope();
        var store = new RunStoreFacade(scope.ServiceProvider.GetRequiredService<DbContextOptions<PlatformDbContext>>(),
            AdmitAllBackupAdmission.Instance, new BackupPlatform.ManagedService.Quota.QuotaOptions().ReservationTimeToLive);
        return await store.ListRunsAsync(scenario.Setup.Tenant.Id, jobId, 100, default);
    }

    private async Task<int> RunCountAsync(Guid jobId)
    {
        await using var context = database.CreatePlatformContext();
        return context.BackupRuns.Count(run => run.JobId == jobId);
    }

    [Fact]
    public async Task DisablingAJobPreventsLaterRuns()
    {
        var clock = new MutableClock(H(0, 59, 59));
        await using var scenario = await BackupApiScenario.CreateAsync(database, Quick, clock);
        var jobId = (await CreateQuickJobAsync(scenario)).GetProperty("id").GetGuid();
        clock.Advance(TimeSpan.FromSeconds(2));
        await WaitAsync(async () => await RunCountAsync(jobId) >= 1 ? "ready" : null);

        using var disabled = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + $"/backup-jobs/{jobId}/disable");
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        var runsWhenDisabled = await RunCountAsync(jobId);
        clock.Advance(TimeSpan.FromHours(1));

        await using var scope = scenario.World.Factory.Services.CreateAsyncScope();
        var late = await scope.ServiceProvider.GetRequiredService<BackupScheduleService>().EvaluateAsync(scenario.Setup.Tenant.Id, jobId, default);
        Assert.Null(late.CreatedRunId);
        Assert.Equal(runsWhenDisabled, await RunCountAsync(jobId));
    }

    [Fact]
    public async Task ChangingTheCronKeepsTheRunsAlreadyCreated()
    {
        var clock = new MutableClock(H(0, 59, 59));
        await using var scenario = await BackupApiScenario.CreateAsync(database, Quick, clock);
        var jobId = (await CreateQuickJobAsync(scenario)).GetProperty("id").GetGuid();
        clock.Advance(TimeSpan.FromSeconds(2));
        await WaitAsync(async () => await RunCountAsync(jobId) >= 1 ? "ready" : null);
        var first = (await RunsAsync(scenario, jobId)).OrderBy(run => run.CreatedAt).First();

        using var changed = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{jobId}/plan",
            new { entries = new[] { new { backupType = "Full", schedule = new { cronExpression = "17 * * * *", timeZone = "UTC", missedRunGraceSeconds = 60 } } } });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        var next = AgentWorld.ReadJson(changed).GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("nextOccurrenceAt").GetDateTimeOffset();
        Assert.Equal(17, next.Minute);
        var again = (await RunsAsync(scenario, jobId)).Single(run => run.Id == first.Id);
        Assert.Equal((first.ScheduledOccurrence, first.CreatedAt, first.TriggerType), (again.ScheduledOccurrence, again.CreatedAt, again.TriggerType));
    }

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> probe) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await probe() is { } value) return value;
            await Task.Delay(250);
        }
        throw new Xunit.Sdk.XunitException("Timed out waiting for the scheduled run.");
    }
}
