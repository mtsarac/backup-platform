using System.Net;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupUiApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task OperatorJobEditChangesFutureRunsWithoutChangingExistingSnapshots()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync(overlapPolicy: "Queue");
        var first = await scenario.StartRunAsync(job);
        var session = await scenario.SessionAsync();
        var body = new { name = "Updated job", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration { Database = "updated-database", Host = "sql-server", IntegratedSecurity = true, Destinations = BackupTestDestinations.LocalAgent, EncryptionPolicy = "Off" },
            retryPolicy = new { maxAttempts = 5 }, overlapPolicy = "Queue" };
        using var edited = await session.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal("Updated job", AgentWorld.ReadJson(edited).GetProperty("name").GetString());
        var second = await scenario.StartRunAsync(job);
        Assert.Equal("master", (await scenario.RunAsync(first)).GetProperty("configuration").GetProperty("database").GetString());
        var future = await scenario.RunAsync(second);
        Assert.Equal("updated-database", future.GetProperty("configuration").GetProperty("database").GetString());
        Assert.Equal(5, future.GetProperty("retry").GetProperty("maxAttempts").GetInt32());
        Assert.Equal("Updated job", future.GetProperty("jobName").GetString());
        using var list = await session.GetAsync(scenario.Root + "/backup-jobs");
        var listed = Assert.Single(AgentWorld.ReadJson(list).EnumerateArray());
        Assert.Equal(job, listed.GetProperty("id").GetGuid());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, listed.GetProperty("agentName").ValueKind);
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, listed.GetProperty("lastRun").ValueKind);
    }

    [Fact]
    public async Task ListsOfAParentThatIsNotThisTenantsAreNotFoundInsteadOfEmpty()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        using var own = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{job}/runs");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var other = await scenario.World.CreateTenantAsync();

        foreach (var path in new[] { $"/backup-jobs/{job}/runs", $"/backup-jobs/{Guid.NewGuid()}/runs", $"/backup-artifacts/{Guid.NewGuid()}/repairs" })
        {
            using var foreign = await other.Admin.GetAsync(BackupApiScenario.RootOf(other) + path);
            using var missing = await other.Admin.GetAsync(BackupApiScenario.RootOf(other) + path.Replace(job.ToString(), Guid.NewGuid().ToString()));
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        using var filtered = await scenario.Admin.GetAsync(scenario.Root + $"/backup-runs?jobId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
    }

    [Fact]
    public async Task NonMemberCannotEditAndEditsRequireAntiforgery()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var viewer = await scenario.SessionAsync(member: false);
        var body = BackupApiScenario.JobBody(scenario.Agent.AgentId);
        using var forbidden = await viewer.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body);
        using var csrf = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body, includeAntiforgery: false);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        foreach (var resource in new[] { "/backup-jobs", "/dashboard", "/backup-runs?page=1" })
        {
            using var response = await scenario.Admin.GetAsync(scenario.Root + resource);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(scenario.Agent.Secret, json);
            Assert.DoesNotContain("leaseToken", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("idempotencyKey", json, StringComparison.OrdinalIgnoreCase);
        }
        var other = await scenario.World.CreateTenantAsync();
        using var hidden = await other.Admin.SendAsync(HttpMethod.Put, BackupApiScenario.RootOf(other) + $"/backup-jobs/{job}", body);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var crossAgent = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", BackupApiScenario.JobBody((await scenario.World.EnrollAsync(other)).AgentId));
        Assert.Equal(HttpStatusCode.NotFound, crossAgent.StatusCode);
    }

    [Fact]
    public async Task JobValidationReturnsSafeFieldWithoutEchoingInput()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var hostile = "password-secret/../../outside";
        var body = new { name = "Invalid", agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = BackupTestDestinations.LocalAgent, StoragePrefix = hostile, EncryptionPolicy = "Off" } };
        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("configuration.storagePrefix", AgentWorld.ReadJson(response).GetProperty("field").GetString());
        Assert.Equal("invalid_value", AgentWorld.ReadJson(response).GetProperty("code").GetString());
        Assert.DoesNotContain(hostile, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HistoryTraversesBeyondOneHundredWithCombinedFiltersAndTenantIsolation()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync(overlapPolicy: "Queue");
        var created = scenario.Clock.GetUtcNow();
        for (var index = 0; index < 105; index++) await scenario.StartRunAsync(job, $"history-{index}");
        var other = await scenario.World.CreateTenantAsync();
        using var isolated = await other.Admin.GetAsync(BackupApiScenario.RootOf(other) + "/backup-runs?page=1&pageSize=100");
        Assert.Equal(0, AgentWorld.ReadJson(isolated).GetProperty("totalCount").GetInt64());
        var instant = Uri.EscapeDataString(created.ToString("O"));
        var filter = $"&jobId={job}&agentId={scenario.Agent.AgentId}&status=Pending&trigger=Manual&from={instant}&to={instant}";
        var found = new HashSet<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            using var response = await scenario.Admin.GetAsync(scenario.Root + $"/backup-runs?page={page}&pageSize=50" + filter);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = AgentWorld.ReadJson(response);
            Assert.Equal(105, json.GetProperty("totalCount").GetInt64());
            Assert.Equal(page, json.GetProperty("page").GetInt32());
            foreach (var item in json.GetProperty("items").EnumerateArray()) Assert.True(found.Add(item.GetProperty("id").GetGuid()));
        }
        Assert.Equal(105, found.Count);
        using var filteredEmpty = await scenario.Admin.GetAsync(scenario.Root + "/backup-runs?page=1&status=Failed");
        Assert.Equal(0, AgentWorld.ReadJson(filteredEmpty).GetProperty("totalCount").GetInt64());
        using var invalid = await scenario.Admin.GetAsync(scenario.Root + "/backup-runs?page=0");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var numericStatus = await scenario.Admin.GetAsync(scenario.Root + "/backup-runs?status=1");
        Assert.Equal(HttpStatusCode.BadRequest, numericStatus.StatusCode);
    }

    [Fact]
    public async Task DashboardCountsEntireTenantAndRetryProvenanceIsDurable()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync(overlapPolicy: "Queue");
        var run = await scenario.StartRunAsync(job);
        await scenario.FailNextAsync("StorageUnavailable");
        using var retry = await scenario.RetryRawAsync(run);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("ManualRetry", (await scenario.RunAsync(run)).GetProperty("attempts")[1].GetProperty("trigger").GetString());
        using var history = await scenario.Admin.GetAsync(scenario.Root + "/backup-runs?trigger=Retry&page=1");
        Assert.Equal(1, AgentWorld.ReadJson(history).GetProperty("totalCount").GetInt64());
        for (var index = 0; index < 10; index++) await scenario.StartRunAsync(job);
        using var dashboard = await scenario.Admin.GetAsync(scenario.Root + "/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        var data = AgentWorld.ReadJson(dashboard);
        Assert.Equal(11, data.GetProperty("runs").GetProperty("active").GetInt32());
        Assert.Equal(8, data.GetProperty("recentRuns").GetArrayLength());
        Assert.Equal(1, data.GetProperty("jobs").GetProperty("total").GetInt32());
        Assert.Equal(1, data.GetProperty("agents").GetProperty("total").GetInt32());
        foreach (var name in new[] { "running", "retryPending", "cancellationRequested", "storageFailedLast24Hours", "replicationInsufficientLast24Hours" })
            Assert.True(data.GetProperty("runs").TryGetProperty(name, out _));
    }

    [Fact]
    public async Task CooperativeCancellationHasDistinctReadStatusAndFilterUntilAgentAcknowledges()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        var claim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(claim);
        using var cancel = await scenario.CancelRawAsync(run);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal("CancellationRequested", AgentWorld.ReadJson(cancel).GetProperty("status").GetString());
        using var filtered = await scenario.Admin.GetAsync(scenario.Root + "/backup-runs?status=CancellationRequested&page=1");
        Assert.Equal(1, AgentWorld.ReadJson(filtered).GetProperty("totalCount").GetInt64());
        using var running = await scenario.Admin.GetAsync(scenario.Root + "/backup-runs?status=Running&page=1");
        Assert.Equal(0, AgentWorld.ReadJson(running).GetProperty("totalCount").GetInt64());
        using var completed = await scenario.FailRawAsync(claim, "DatabaseUnavailable");
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        Assert.Equal("Cancelled", (await scenario.RunAsync(run)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AutomaticRetryAttemptUsesStoredProvenance()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var run = await scenario.StartRunAsync(job);
        await scenario.FailNextAsync("DatabaseUnavailable");
        scenario.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await scenario.ScanRetriesAsync());
        Assert.Equal("AutomaticRetry", (await scenario.RunAsync(run)).GetProperty("attempts")[1].GetProperty("trigger").GetString());
    }

    private static object FullEdit(Guid agentId, string name, object? plan = null, object? retention = null, bool? enabled = null) => new
    {
        name,
        agentId,
        configuration = new BackupExecutionConfiguration { Database = "master", Host = "sql-server", IntegratedSecurity = true, Destinations = BackupTestDestinations.LocalBackend, EncryptionPolicy = "Off" },
        plan,
        retention,
        enabled
    };

    private static object FullPlan(string? cron = "0 3 * * *", string? zone = "UTC", bool? enabled = null, double? grace = null) =>
        new { entries = new[] { new { backupType = "Full", schedule = new { enabled, cronExpression = cron, timeZone = zone, missedRunGraceSeconds = grace } } } };

    [Fact]
    public async Task OneRequestChangesGeneralScheduleRetentionAndEnabledTogether()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var body = FullEdit(scenario.Agent.AgentId, "Atomic edit",
            plan: FullPlan("*/20 * * * *", grace: 900),
            retention: new { enabled = true, keepForSeconds = 7200, deleteGracePeriodSeconds = 3600 }, enabled: false);
        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var read = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{job}");
        var json = AgentWorld.ReadJson(read);
        Assert.Equal("Atomic edit", json.GetProperty("name").GetString());
        Assert.False(json.GetProperty("enabled").GetBoolean());
        Assert.Equal("*/20 * * * *", json.GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("cronExpression").GetString());
        Assert.Equal(7200, json.GetProperty("retention").GetProperty("keepForSeconds").GetDouble());

        using var disabled = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", FullEdit(scenario.Agent.AgentId, "Atomic edit", plan: FullPlan(enabled: false), enabled: true));
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        using var after = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{job}");
        Assert.False(AgentWorld.ReadJson(after).GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("enabled").GetBoolean());
        Assert.True(AgentWorld.ReadJson(after).GetProperty("enabled").GetBoolean());
    }

    [Theory]
    [InlineData("schedule")]
    [InlineData("retention")]
    [InlineData("conflict")]
    public async Task AnyInvalidPartRejectsTheWholeEditAndChangesNothing(string invalidPart)
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        var validPlan = FullPlan();
        var validRetention = new { enabled = true, keepForSeconds = 7200, deleteGracePeriodSeconds = 3600 };
        var body = invalidPart switch
        {
            "schedule" => FullEdit(scenario.Agent.AgentId, "Must not apply", FullPlan("not a cron"), validRetention, false),
            "retention" => FullEdit(scenario.Agent.AgentId, "Must not apply", validPlan, new { enabled = true, keepForSeconds = 1, deleteGracePeriodSeconds = 1 }, false),
            _ => FullEdit(scenario.Agent.AgentId, "Must not apply", new { entries = new object[] { new { backupType = "Full", schedule = new { cronExpression = "0 3 * * *", timeZone = "UTC" } }, new { backupType = "Full", schedule = new { cronExpression = "0 4 * * *", timeZone = "UTC" } } } }, validRetention, false)
        };
        using var before = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{job}");
        var original = await before.Content.ReadAsStringAsync();
        using var response = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var after = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{job}");
        Assert.Equal(original, await after.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateCanStartDisabledInTheSameRequest()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var body = FullEdit(scenario.Agent.AgentId, "Created disabled", plan: FullPlan(), enabled: false);
        using var response = await scenario.CreateJobRawAsync(body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = AgentWorld.ReadJson(response);
        Assert.False(json.GetProperty("enabled").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("nextOccurrenceAt").ValueKind);
    }

    [Fact]
    public async Task JobOfARevokedAgentCanStillBeDisabledThroughTheEdit()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        using var revoke = await scenario.Admin.SendAsync(HttpMethod.Post, scenario.Root + $"/agents/{scenario.Agent.AgentId}/revoke");
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using var edit = await scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}", FullEdit(scenario.Agent.AgentId, "Renamed after revoke", enabled: false));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.False(AgentWorld.ReadJson(edit).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task ManualIdempotencyKeysCannotUseTheSchedulersReservedPrefix()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync();
        using var reserved = await scenario.StartRawAsync(job, "scheduled-20300101T000000000Z");
        Assert.Equal(HttpStatusCode.BadRequest, reserved.StatusCode);
    }

    [Fact]
    public async Task ConcurrentAtomicEditsAndManualStartsNeverCorruptTheJobOrFailWithServerErrors()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var job = await scenario.CreateJobAsync(overlapPolicy: "Queue");
        var edits = Enumerable.Range(0, 16).Select(index => scenario.Admin.SendAsync(HttpMethod.Put, scenario.Root + $"/backup-jobs/{job}",
            FullEdit(scenario.Agent.AgentId, $"Edit {index}", index % 2 == 0 ? FullPlan($"{index} 3 * * *") : FullPlan(enabled: false),
                new { enabled = true, keepForSeconds = 7200 + index, deleteGracePeriodSeconds = 3600 }, enabled: true)));
        var starts = Enumerable.Range(0, 16).Select(index => scenario.StartRawAsync(job, $"concurrent-{index}"));
        var responses = await Task.WhenAll(edits.Concat(starts));
        try
        {
            Assert.All(responses, response => Assert.True((int)response.StatusCode < 500, $"Unexpected {(int)response.StatusCode}."));
            Assert.Equal(1, responses.Take(16).Count(response => response.StatusCode == HttpStatusCode.OK));
            Assert.Equal(15, responses.Take(16).Count(response => response.StatusCode == HttpStatusCode.Conflict));
            Assert.Equal(16, responses.Skip(16).Count(response => response.StatusCode == HttpStatusCode.OK));
            using var read = await scenario.Admin.GetAsync(scenario.Root + $"/backup-jobs/{job}");
            var json = AgentWorld.ReadJson(read);
            var index = int.Parse(json.GetProperty("name").GetString()!["Edit ".Length..]);
            Assert.Equal(7200 + index, json.GetProperty("retention").GetProperty("keepForSeconds").GetDouble());
            Assert.Equal(index % 2 == 0, json.GetProperty("plan").GetProperty("entries")[0].GetProperty("schedule").GetProperty("enabled").GetBoolean());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    [Fact]
    public async Task JobListEnabledFilterExecutesInSqlAcrossActiveDisabledArchivedAndRevokedJobs()
    {
        var sqlLog = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.AddScoped<BackupPlatform.Application.Backups.IBackupUiStore>(provider =>
            {
                var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<BackupPlatform.Infrastructure.Persistence.PlatformDbContext>()
                    .UseNpgsql(fixture.ConnectionString)
                    .AddInterceptors(new SqlCaptureInterceptor(sqlLog))
                    .Options;
                return new BackupPlatform.Infrastructure.Backups.PostgreSqlBackupUiStore(options, provider.GetRequiredService<BackupPlatform.Application.Tenancy.ITenantContext>());
            });
        });
        var setup = await world.CreateTenantAsync();
        var activeAgent = await world.DeclareBackupCapabilityAsync(await world.EnrollAsync(setup));
        var revokedAgent = await world.DeclareBackupCapabilityAsync(await world.EnrollAsync(setup, Guid.NewGuid()));
        var root = BackupApiScenario.RootOf(setup);

        async Task<Guid> CreateJobAsync(Guid agentId, string name)
        {
            using var res = await setup.Admin.SendAsync(HttpMethod.Post, root + "/backup-jobs", new
            {
                name,
                agentId,
                configuration = new BackupExecutionConfiguration { Database = name, Host = "sql-server", IntegratedSecurity = true, Destinations = BackupTestDestinations.LocalAgent, EncryptionPolicy = "Off" }
            });
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            return AgentWorld.ReadJson(res).GetProperty("id").GetGuid();
        }

        var enabledJob = await CreateJobAsync(activeAgent.AgentId, "job_enabled");
        var disabledJob = await CreateJobAsync(activeAgent.AgentId, "job_disabled");
        var archivedJob = await CreateJobAsync(activeAgent.AgentId, "job_archived");
        var revokedAgentJob = await CreateJobAsync(revokedAgent.AgentId, "job_revoked_agent");

        using (var r = await setup.Admin.SendAsync(HttpMethod.Post, root + $"/backup-jobs/{disabledJob}/disable")) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using (var r = await setup.Admin.SendAsync(HttpMethod.Delete, root + $"/backup-jobs/{archivedJob}")) Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        using (var r = await setup.Admin.SendAsync(HttpMethod.Post, root + $"/agents/{revokedAgent.AgentId}/revoke")) Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);

        await using (var db = fixture.CreatePlatformContext())
        {
            var stored = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.BackupJobs, row => row.Id == revokedAgentJob);
            stored.Enable(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        while (sqlLog.TryDequeue(out _)) { }
        using var enabledRes = await setup.Admin.GetAsync(root + "/backup-jobs?enabled=true");
        Assert.Equal(HttpStatusCode.OK, enabledRes.StatusCode);
        Assert.Equal([enabledJob], AgentWorld.ReadJson(enabledRes).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray());
        var enabledSql = Assert.Single(sqlLog, text => text.Contains("b.\"ArchivedAt\"", StringComparison.Ordinal));
        var whereClause = enabledSql[enabledSql.IndexOf("WHERE", StringComparison.Ordinal)..];
        Assert.Contains("b.\"Enabled\"", whereClause, StringComparison.Ordinal);

        while (sqlLog.TryDequeue(out _)) { }
        using var disabledRes = await setup.Admin.GetAsync(root + "/backup-jobs?enabled=false");
        Assert.Equal(HttpStatusCode.OK, disabledRes.StatusCode);
        Assert.Equal([disabledJob, revokedAgentJob], AgentWorld.ReadJson(disabledRes).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray());
        var disabledSql = Assert.Single(sqlLog, text => text.Contains("b.\"ArchivedAt\"", StringComparison.Ordinal));
        Assert.Contains("b.\"Enabled\"", disabledSql[disabledSql.IndexOf("WHERE", StringComparison.Ordinal)..], StringComparison.Ordinal);

        using var enabledWithArchived = await setup.Admin.GetAsync(root + "/backup-jobs?enabled=true&includeArchived=true");
        Assert.Equal(HttpStatusCode.OK, enabledWithArchived.StatusCode);
        Assert.Equal([enabledJob], AgentWorld.ReadJson(enabledWithArchived).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray());

        using var disabledWithArchived = await setup.Admin.GetAsync(root + "/backup-jobs?enabled=false&includeArchived=true");
        Assert.Equal(HttpStatusCode.OK, disabledWithArchived.StatusCode);
        Assert.Equal([archivedJob, disabledJob, revokedAgentJob], AgentWorld.ReadJson(disabledWithArchived).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToArray());
    }

    private sealed class SqlCaptureInterceptor(System.Collections.Concurrent.ConcurrentQueue<string> log) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override System.Threading.Tasks.ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            log.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
