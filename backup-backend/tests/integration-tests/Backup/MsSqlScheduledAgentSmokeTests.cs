using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;

namespace BackupPlatform.IntegrationTests.Backup;

public sealed class MsSqlScheduledAgentSmokeTests(PostgreSqlFixture database, ITestOutputHelper output) : IClassFixture<PostgreSqlFixture>
{
    private static Dictionary<string, string?> Backend(bool seconds) => new()
    {
        ["Backups:Scheduling:Enabled"] = "true",
        ["Backups:Scheduling:ReconcileInterval"] = seconds ? "00:00:01" : "00:00:05",
        ["Backups:Scheduling:AllowSecondPrecisionCron"] = seconds ? "true" : "false"
    };

    [Fact]
    public async Task AScheduledOccurrenceCreatesARunTheRealAgentClaimsAndRunsAsAVerifiedFullBackup()
    {
        await using var sql = new OrchestrationSqlSource();
        await sql.InitializeAsync();
        await using var world = await AgentWorld.CreateAsync(database, clock: new MutableClock(live: true), kestrel: true, configuration: Backend(seconds: true));
        var tenant = await world.CreateTenantAsync();
        await world.EntitleAsync(tenant.Tenant);
        var agent = await world.DeclareBackupCapabilityAsync(await world.EnrollAsync(tenant));
        await using var host = await AgentHostSmokeProcess.StartAsync(world, agent, output.WriteLine);
        await WaitForAgentAsync(world, agent, host);

        var created = await CreateJobAsync(tenant, agent, MsSqlManualAgentSmokeTests.Configuration(sql, sql.DatabaseName),
            new { cronExpression = "*/2 * * * * *", timeZone = "UTC", missedRunGraceSeconds = 300 }, "Skip");
        var jobId = created.GetProperty("id").GetGuid();
        var next = created.GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("nextOccurrenceAt").GetDateTimeOffset();
        Assert.Equal(0, next.Second % 2);
        Assert.Equal(0, next.Millisecond);

        var first = await WaitForRunsAsync(tenant, jobId, host, runs => runs.Any(run => Status(run) == "Succeeded"));
        await DisableAsync(tenant, jobId);
        var runs = await WaitForRunsAsync(tenant, jobId, host, all => all.All(IsTerminal));

        var run = runs.Where(r => Status(r) == "Succeeded").OrderBy(r => r.GetProperty("scheduledFor").GetDateTimeOffset()).First();
        Assert.Equal("Scheduled", run.GetProperty("triggerType").GetString());
        var occurrence = run.GetProperty("scheduledFor").GetDateTimeOffset();
        Assert.Equal(0, occurrence.Second % 2);
        Assert.Equal(occurrence, first.Min(r => r.GetProperty("scheduledFor").GetDateTimeOffset()));
        var delay = run.GetProperty("scheduleDelaySeconds").GetDouble();
        Assert.InRange(delay, 0, 40);
        var attempt = Assert.Single(Attempts(run));
        Assert.Equal("Scheduled", attempt.GetProperty("trigger").GetString());
        Assert.Equal("Succeeded", attempt.GetProperty("status").GetString());
        var artifact = Assert.Single(attempt.GetProperty("artifacts").EnumerateArray());
        var replica = Assert.Single(artifact.GetProperty("replicas").EnumerateArray());
        Assert.Equal("Verified", replica.GetProperty("verificationState").GetString());
        var physical = Path.Combine(host.StorageDirectory, replica.GetProperty("key").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        await using (var stored = File.OpenRead(physical))
        {
            var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(stored));
            Assert.Equal(checksum, artifact.GetProperty("sourceChecksum").GetString());
            Assert.Equal(checksum, artifact.GetProperty("artifactChecksum").GetString());
            Assert.Equal(stored.Length, artifact.GetProperty("sizeBytes").GetInt64());
        }

        var instants = runs.Select(r => r.GetProperty("scheduledFor").GetDateTimeOffset()).ToList();
        Assert.Equal(instants.Count, instants.Distinct().Count());
        var occurrences = await OccurrencesAsync(database, jobId);
        Assert.Equal(runs.Count, occurrences.Count(o => o.Outcome == BackupOccurrenceOutcome.RunCreated));
        Assert.Equal(runs.Count(r => Status(r) == "Succeeded"), await sql.FullBackupCountAsync());
        Assert.Equal(runs.Count(r => Status(r) == "Succeeded"), Directory.GetFiles(host.StorageDirectory, "*", SearchOption.AllDirectories).Length);
        output.WriteLine("Scheduled smoke: occurrence {0:O}, run created {1:F1}s later by the scheduler, claimed by the real Agent.Host, MSSQL full backup Succeeded " +
            "(attempt trigger Scheduled), SHA256 source==artifact==replica; {2} run(s), {3} SQL backup(s).", occurrence, delay, runs.Count, await sql.FullBackupCountAsync());
    }

    [Fact]
    public async Task AnOccurrenceMissedWhileTheBackendWasDownProducesExactlyOneCatchUpRunAfterTheRestartWithinGrace()
    {
        await using var sql = new OrchestrationSqlSource();
        await sql.InitializeAsync();
        var clock = new MutableClock(live: true);
        TenantSetup tenant;
        EnrolledAgent agent;
        Guid jobId;
        DateTimeOffset shutdownAt;
        await using (var first = await AgentWorld.CreateAsync(database, clock: clock, kestrel: true, configuration: Backend(seconds: false)))
        {
            tenant = await first.CreateTenantAsync();
            await first.EntitleAsync(tenant.Tenant);
            agent = await first.DeclareBackupCapabilityAsync(await first.EnrollAsync(tenant));
            await using var firstHost = await AgentHostSmokeProcess.StartAsync(first, agent, output.WriteLine);
            await WaitForAgentAsync(first, agent, firstHost);
            await WaitForSecondAsync(5, 35);
            var created = await CreateJobAsync(tenant, agent, MsSqlManualAgentSmokeTests.Configuration(sql, sql.DatabaseName),
                new { cronExpression = "* * * * *", timeZone = "UTC", missedRunGraceSeconds = 300 }, "Skip");
            jobId = created.GetProperty("id").GetGuid();
            shutdownAt = DateTimeOffset.UtcNow;
        }
        Assert.Equal(0, await RunCountAsync(jobId));

        await WaitForSecondAsync(5, 35, minimumElapsed: TimeSpan.FromSeconds(65), since: shutdownAt);
        var restartAt = DateTimeOffset.UtcNow;
        Assert.Equal(0, await RunCountAsync(jobId));

        await using var world = await AgentWorld.CreateAsync(database, clock: clock, kestrel: true, configuration: Backend(seconds: false));
        var admin = await world.SignInAsync(tenant.Account);
        tenant = tenant with { Admin = admin };
        await using var host = await AgentHostSmokeProcess.StartAsync(world, agent, output.WriteLine);
        var runs = await WaitForRunsAsync(tenant, jobId, host, found => found.Any(run => Status(run) == "Succeeded"));
        await DisableAsync(tenant, jobId);
        runs = await WaitForRunsAsync(tenant, jobId, host, all => all.All(IsTerminal));

        var missed = (await OccurrencesAsync(database, jobId)).Where(o => o.ScheduledAt <= restartAt).ToList();
        Assert.True(missed.Count >= 1, $"at least one occurrence must have passed while down; saw {missed.Count}");
        var latestMissed = missed.Max(o => o.ScheduledAt);
        var catchUp = Assert.Single(runs, run => run.GetProperty("scheduledFor").GetDateTimeOffset() <= restartAt);
        Assert.Equal(latestMissed, catchUp.GetProperty("scheduledFor").GetDateTimeOffset());
        Assert.Equal("Succeeded", Status(catchUp));
        Assert.Equal("Scheduled", catchUp.GetProperty("triggerType").GetString());
        Assert.Equal(missed.Count - 1, missed.Count(o => o.Outcome is BackupOccurrenceOutcome.MissedSuperseded or BackupOccurrenceOutcome.MissedGraceExpired));
        Assert.All(missed.Where(o => o.Outcome != BackupOccurrenceOutcome.RunCreated), o => Assert.Null(o.RunId));
        Assert.True(catchUp.GetProperty("scheduleDelaySeconds").GetDouble() >= 1, "created after the outage, not on time");
        Assert.Equal(runs.Count(run => Status(run) == "Succeeded"), await sql.FullBackupCountAsync());
        output.WriteLine("Restart smoke: backend down {0:F0}s, {1} occurrences passed ({2}); after restart ONE catch-up run for {3:O}, the others recorded Missed*, run Succeeded on the real agent; {4} SQL backup(s).",
            (restartAt - shutdownAt).TotalSeconds, missed.Count, string.Join(",", missed.Select(o => o.Outcome.ToString())), latestMissed, await sql.FullBackupCountAsync());
    }

    private static async Task<JsonElement> CreateJobAsync(TenantSetup tenant, EnrolledAgent agent, BackupExecutionConfiguration configuration, object schedule, string overlap)
    {
        using var response = await tenant.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{tenant.Tenant.Id.Value}/backup-jobs",
            new { name = "Real scheduled SQL backup", agentId = agent.AgentId, configuration, overlapPolicy = overlap, plan = new { entries = new[] { new { backupType = "Full", schedule } } } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    private static async Task DisableAsync(TenantSetup tenant, Guid jobId)
    {
        using var response = await tenant.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{tenant.Tenant.Id.Value}/backup-jobs/{jobId}/disable");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<List<JsonElement>> RunsAsync(TenantSetup tenant, Guid jobId)
    {
        using var response = await tenant.Admin.GetAsync($"/api/tenants/{tenant.Tenant.Id.Value}/backup-jobs/{jobId}/runs?pageSize=100");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response).GetProperty("items").EnumerateArray().OrderBy(run => run.GetProperty("createdAt").GetDateTimeOffset()).ToList();
    }

    private static async Task<List<BackupScheduleOccurrence>> OccurrencesAsync(PostgreSqlFixture database, Guid jobId)
    {
        await using var context = database.CreatePlatformContext();
        return await context.BackupScheduleOccurrences.AsNoTracking().Where(o => o.JobId == jobId)
            .OrderBy(o => o.ScheduledAt).ToListAsync();
    }

    private static async Task<List<JsonElement>> WaitForRunsAsync(TenantSetup tenant, Guid jobId, AgentHostSmokeProcess host, Func<List<JsonElement>, bool> reached)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        List<JsonElement> last = [];
        try
        {
            while (true)
            {
                host.AssertAlive();
                last = await RunsAsync(tenant, jobId);
                if (reached(last)) return last;
                await Task.Delay(200, timeout.Token);
            }
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("The expected scheduled-run state was not reached within 4 minutes. Runs: " + string.Join(", ", last.Select(Status)));
        }
    }

    private static async Task WaitForAgentAsync(AgentWorld world, EnrolledAgent agent, AgentHostSmokeProcess host)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!timeout.IsCancellationRequested)
        {
            host.AssertAlive();
            if (await world.ConnectivityOfAsync(agent.AgentId) is not null) return;
            await Task.Delay(200);
        }
        throw new TimeoutException("The real Agent.Host never reported in.");
    }

    private static async Task WaitForSecondAsync(int from, int to, TimeSpan? minimumElapsed = null, DateTimeOffset? since = null)
    {
        while (true)
        {
            var now = DateTimeOffset.UtcNow;
            var seconds = now.Second + now.Millisecond / 1000.0;
            if (seconds >= from && seconds <= to && (minimumElapsed is null || now - since >= minimumElapsed)) return;
            await Task.Delay(250);
        }
    }

    private async Task<int> RunCountAsync(Guid jobId)
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(database.ConnectionString);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM backup_runs WHERE \"JobId\" = @job", connection);
        command.Parameters.AddWithValue("job", jobId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Status(JsonElement run) => run.GetProperty("status").GetString()!;
    private static bool IsTerminal(JsonElement run) => Status(run) is "Succeeded" or "Failed" or "Cancelled" or "AgentLost";
    private static List<JsonElement> Attempts(JsonElement run) => run.GetProperty("attempts").EnumerateArray().OrderBy(a => a.GetProperty("number").GetInt32()).ToList();
}
