using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using System.Net;
using System.Text.Json;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Identity;
using static BackupPlatform.IntegrationTests.BackupStoreHarness;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupJobHistoryIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static async Task<Guid> CreateJobAsync(PostgreSqlFixture fixture, BackupApiScenario scenario, Guid tenantId, Guid agentId, string root)
    {
        await EnsureConnectionAsync(fixture, new TenantId(tenantId), "local");
        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, root + "/backup-jobs", BackupApiScenario.JobBody(agentId, new { maxAttempts = 3 }, "Queue"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return AgentWorld.ReadJson(response).GetProperty("id").GetGuid();
    }

    private static async Task SeedAsync(PostgreSqlFixture fixture, Guid tenantId, Guid jobId, Guid agentId, int runCount, int occurrenceCount)
    {
        await fixture.ExecuteAsync($$"""
            INSERT INTO backup_runs ("Id","TenantId","JobId","AgentId","Configuration","OverlapPolicy","IdempotencyKey","Status","CurrentAttemptNumber","RetryState","BackupType","TriggerType","CreatedAt","CompletedAt","RetentionDeleteGrace","RetentionEnabled","RetentionKeepFor","RetryBackoff","RetryInitialDelay","RetryJitter","RetryMaxAttempts","RetryMaxDelay")
            SELECT gen_random_uuid(), '{{tenantId}}', '{{jobId}}', '{{agentId}}', '{"Database":"master","Destinations":[]}'::jsonb, 'Queue', 'seed-' || g, 5, 1, 0,
                CASE WHEN g % 3 = 0 THEN 'Full' WHEN g % 3 = 1 THEN 'Differential' ELSE 'TransactionLog' END,
                'Manual', '2026-01-01T00:00:00Z'::timestamptz + (g || ' minutes')::interval, '2026-01-01T00:01:00Z'::timestamptz + (g || ' minutes')::interval,
                interval '1 minute', false, interval '30 days', 1, interval '1 minute', 0.5, 3, interval '10 minutes'
            FROM generate_series(1, {{runCount}}) AS g
            """);
        await fixture.ExecuteAsync($$"""
            INSERT INTO backup_schedule_occurrences ("Id","TenantId","JobId","ScheduledAt","BackupType","Outcome","Reason","DecidedAt")
            SELECT gen_random_uuid(), '{{tenantId}}', '{{jobId}}', '2026-01-01T00:00:30Z'::timestamptz + (g || ' minutes')::interval,
                CASE WHEN g % 3 = 0 THEN 'Full' WHEN g % 3 = 1 THEN 'Differential' ELSE 'TransactionLog' END,
                CASE WHEN g % 4 = 0 THEN 'MissedGraceExpired' WHEN g % 4 = 1 THEN 'MissedSuperseded' WHEN g % 4 = 2 THEN 'JobDisabled' ELSE 'AdmissionDenied' END,
                CASE WHEN g % 4 = 0 THEN 'grace_elapsed' WHEN g % 4 = 1 THEN 'superseded_by_later_occurrence' WHEN g % 4 = 2 THEN 'job_disabled' ELSE 'chain_required' END,
                '2026-01-01T00:01:30Z'::timestamptz + (g || ' minutes')::interval
            FROM generate_series(1, {{occurrenceCount}}) AS g
            """);
    }

    private static async Task<JsonElement> GetAsync(BackupApiScenario scenario, Guid tenantId, Guid jobId, string query, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await scenario.Admin.GetAsync($"/api/tenants/{tenantId}/backup-jobs/{jobId}/history?{query}");
        Assert.Equal(expected, response.StatusCode);
        return expected == HttpStatusCode.OK ? AgentWorld.ReadJson(response) : default;
    }

    [Fact]
    public async Task PagesFiltersAndSortsRunsAndOccurrencesInSqlWithinTheTenant()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenantA = scenario.Setup.Tenant.Id.Value;
        var job = await CreateJobAsync(fixture, scenario, tenantA, scenario.Agent.AgentId, scenario.Root);
        await SeedAsync(fixture, tenantA, job, scenario.Agent.AgentId, 130, 40);

        var other = await scenario.World.CreateTenantAsync();
        var tenantB = other.Tenant.Id.Value;

        var first = await GetAsync(scenario, tenantA, job, "page=1&pageSize=25");
        Assert.Equal(170, first.GetProperty("totalCount").GetInt64());
        Assert.Equal(25, first.GetProperty("items").GetArrayLength());
        var third = await GetAsync(scenario, tenantA, job, "page=3&pageSize=25");
        var thirdItems = third.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(25, thirdItems.Length);
        Assert.NotEqual(first.GetProperty("items")[0].GetProperty("id").GetGuid(), thirdItems[0].GetProperty("id").GetGuid());
        for (var i = 1; i < thirdItems.Length; i++)
            Assert.True(string.CompareOrdinal(thirdItems[i - 1].GetProperty("at").GetString(), thirdItems[i].GetProperty("at").GetString()) >= 0);

        var differential = await GetAsync(scenario, tenantA, job, "type=Differential&page=1&pageSize=100");
        Assert.Equal(58, differential.GetProperty("totalCount").GetInt64());
        Assert.All(differential.GetProperty("items").EnumerateArray(), item => Assert.Equal("Differential", item.GetProperty("backupType").GetString()));

        var skipped = await GetAsync(scenario, tenantA, job, "result=MissedGraceExpired&pageSize=100");
        Assert.Equal(10, skipped.GetProperty("totalCount").GetInt64());
        Assert.All(skipped.GetProperty("items").EnumerateArray(), item =>
        {
            Assert.False(item.GetProperty("isRun").GetBoolean());
            Assert.Equal("MissedGraceExpired", item.GetProperty("result").GetString());
        });

        await GetAsync(scenario, tenantB, job, "page=1&pageSize=25", HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task QueryPlanAtTenThousandRowsUsesTheTenantJobIndexes()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenant = scenario.Setup.Tenant.Id.Value;
        var job = await CreateJobAsync(fixture, scenario, tenant, scenario.Agent.AgentId, scenario.Root);
        var otherJob = await scenario.CreateJobAsync();
        await SeedAsync(fixture, tenant, otherJob, scenario.Agent.AgentId, 10_000, 0);
        await SeedAsync(fixture, tenant, job, scenario.Agent.AgentId, 9_800, 200);
        await fixture.ExecuteAsync("ANALYZE backup_runs; ANALYZE backup_schedule_occurrences;");

        await using var connection = new Npgsql.NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand($"""
            EXPLAIN (FORMAT JSON)
            SELECT * FROM (
                SELECT "Id", "CreatedAt" AS "At", "BackupType" FROM backup_runs WHERE "TenantId" = '{tenant}' AND "JobId" = '{job}'
                UNION ALL
                SELECT "Id", "ScheduledAt" AS "At", "BackupType" FROM backup_schedule_occurrences WHERE "TenantId" = '{tenant}' AND "JobId" = '{job}' AND "Outcome" <> 'RunCreated'
            ) AS history ORDER BY "At" DESC, "Id" LIMIT 25
            """, connection);
        var plan = JsonDocument.Parse(await command.ExecuteScalarAsync() as string ?? "[]");
        var text = plan.RootElement.ToString();
        Assert.True(text.Contains("Index Scan") || text.Contains("Bitmap Index Scan"), text);

        var page = await GetAsync(scenario, tenant, job, "page=1&pageSize=25");
        Assert.Equal(10_000, page.GetProperty("totalCount").GetInt64());
        Assert.Equal(25, page.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task TypedRunFromTheQueryCreatesARunOfThatType()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenant = scenario.Setup.Tenant.Id.Value;
        await EnsureConnectionAsync(fixture, new TenantId(tenant), "local");
        var body = new
        {
            name = "Chain job",
            agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Database = "ERP", Host = "sql-server", IntegratedSecurity = true, CopyOnly = false,
                Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off"
            },
            plan = new
            {
                entries = new[]
                {
                    new { backupType = "Full", schedule = new { enabled = true, cronExpression = "0 2 * * *", timeZone = "UTC" } },
                    new { backupType = "Differential", schedule = new { enabled = true, cronExpression = "0 */6 * * *", timeZone = "UTC" } }
                },
                confirmNextFullIsAnchor = true
            }
        };
        using var created = await scenario.CreateJobRawAsync(body);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var job = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        await using (var context = fixture.CreatePlatformContext())
        {
            context.BackupChains.Add(new BackupChain(Guid.NewGuid(), new TenantId(tenant), job, new AgentId(scenario.Agent.AgentId),
                "ERP", Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow));
            context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(scenario.Agent.AgentId), new TenantId(tenant),
                "mssql.backup.differential", CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
            await context.SaveChangesAsync();
        }

        using var response = await scenario.Admin.SendAsync(HttpMethod.Post, $"{scenario.Root}/backup-jobs/{job}/runs?backupType=Differential",
            headers: [new("Idempotency-Key", "typed-differential-run")]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var run = AgentWorld.ReadJson(response);
        Assert.Equal("Differential", run.GetProperty("backupType").GetString());
        Assert.Equal(BackupStatus.Pending.ToString(), run.GetProperty("status").GetString());
    }

    [Fact]
    public async Task HistoryReturnsAndFiltersCancellationRequestedLikeTheRunList()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var tenant = scenario.Setup.Tenant.Id.Value;
        var job = await CreateJobAsync(fixture, scenario, tenant, scenario.Agent.AgentId, scenario.Root);
        await fixture.ExecuteAsync($$"""
            INSERT INTO backup_runs ("Id","TenantId","JobId","AgentId","Configuration","OverlapPolicy","IdempotencyKey","Status","CurrentAttemptNumber","RetryState","BackupType","TriggerType","CreatedAt","CancellationRequestedAt","RetentionDeleteGrace","RetentionEnabled","RetentionKeepFor","RetryBackoff","RetryInitialDelay","RetryJitter","RetryMaxAttempts","RetryMaxDelay")
            VALUES (gen_random_uuid(), '{{tenant}}', '{{job}}', '{{scenario.Agent.AgentId}}', '{"Database":"master","Destinations":[]}'::jsonb, 'Queue', 'cancel-key', 3, 1, 0, 'Differential', 'Manual', '2026-01-01T00:00:00Z', '2026-01-01T00:02:00Z', interval '1 minute', false, interval '30 days', 1, interval '1 minute', 0.5, 3, interval '10 minutes'),
                   (gen_random_uuid(), '{{tenant}}', '{{job}}', '{{scenario.Agent.AgentId}}', '{"Database":"master","Destinations":[]}'::jsonb, 'Queue', 'running-key', 3, 1, 0, 'Full', 'Manual', '2026-01-01T00:01:00Z', NULL, interval '1 minute', false, interval '30 days', 1, interval '1 minute', 0.5, 3, interval '10 minutes')
            """);

        var all = await GetAsync(scenario, tenant, job, "pageSize=25");
        Assert.Equal(2, all.GetProperty("totalCount").GetInt64());
        Assert.Contains(all.GetProperty("items").EnumerateArray(), item => item.GetProperty("result").GetString() == "CancellationRequested");

        var requested = await GetAsync(scenario, tenant, job, "result=CancellationRequested&pageSize=25");
        Assert.Equal(1, requested.GetProperty("totalCount").GetInt64());
        var item = Assert.Single(requested.GetProperty("items").EnumerateArray());
        Assert.True(item.GetProperty("isRun").GetBoolean());
        Assert.Equal("CancellationRequested", item.GetProperty("result").GetString());
        Assert.Equal("Differential", item.GetProperty("backupType").GetString());

        var running = await GetAsync(scenario, tenant, job, "result=Running&pageSize=25");
        Assert.Equal(1, running.GetProperty("totalCount").GetInt64());
        Assert.Equal("Full", Assert.Single(running.GetProperty("items").EnumerateArray()).GetProperty("backupType").GetString());
    }
}
