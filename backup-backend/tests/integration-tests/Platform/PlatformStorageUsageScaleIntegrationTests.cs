using System.Diagnostics;
using System.Net;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.IntegrationTests.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformStorageUsageScaleIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const long LimitBytes = 1_000_000_000;
    private const int BudgetMs = 3000;

    [Fact]
    public async Task EveryFilterAndSortStaysUnder3SecondsWith1000WorkspacesAnd100000Copies()
    {
        var settings = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Options = "-c statement_timeout=3000" };
        await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<DbContextOptions<PlatformDbContext>>();
            services.AddSingleton(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(settings.ConnectionString).Options);
        });
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var quota = new QuotaWorld(fixture);
        var plan = await quota.PlanAsync(LimitBytes);
        await SeedWorkspacesAsync(quota, plan);
        await SeedCopiesAsync(quota);

        async Task CheckAsync(string query)
        {
            var sw = Stopwatch.StartNew();
            var reply = await CallAsync(admin, HttpMethod.Get, $"/api/platform/storage-usage?{query}");
            sw.Stop();
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            Assert.True(sw.ElapsedMilliseconds < BudgetMs, $"{query} took {sw.ElapsedMilliseconds} ms, expected under {BudgetMs} ms.");
        }

        var attention = await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?needsAttention=true&pageSize=100");
        foreach (var query in Queries())
        {
            await CheckAsync(query);
        }

        foreach (var item in attention.Json.GetProperty("items").EnumerateArray().Take(20))
        {
            var id = item.GetProperty("tenantId").GetGuid();
            var detail = await CallAsync(admin, HttpMethod.Get, $"/api/platform/tenants/{id}/quota");
            Assert.Equal(HttpStatusCode.OK, detail.Status);
            Assert.Equal(item.GetProperty("state").GetString(), detail.Json.GetProperty("state").GetString());
        }
    }

    private static IEnumerable<string> Queries()
    {
        yield return "needsAttention=true&sort=used&dir=desc&pageSize=100";
        yield return "needsAttention=true&sort=state&dir=asc";
        yield return "search=ws-0";
        foreach (var state in new[] { "Normal", "Warning", "Critical", "OverQuota", "Unlimited" })
            yield return $"quotaState={state}";
        foreach (var status in new[] { "Active", "Suspended", "Expired", "NoSubscription" })
            yield return $"subscriptionStatus={status}";
        foreach (var field in new[] { "tenant", "used", "quota", "state" })
            foreach (var dir in new[] { "asc", "desc" })
                yield return $"sort={field}&dir={dir}&pageSize=100";
    }

    private static async Task SeedWorkspacesAsync(QuotaWorld quota, BackupPlatform.ManagedService.Plans.PlanId planId)
    {
        var admin = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.GetAdministrativeConnectionString())
        {
            Database = new NpgsqlConnectionStringBuilder(quota.Database.ConnectionString).Database,
            Username = PostgreSqlFixture.OwnerRole,
            Password = PostgreSqlFixture.OwnerPassword
        }.ConnectionString;
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var seed = new NpgsqlCommand("""
            SELECT set_config('app.platform_operation', 'on', false);
            WITH created AS (
                INSERT INTO tenants ("Id", "Name")
                SELECT gen_random_uuid(), 'ws-' || lpad(g::text, 4, '0') FROM generate_series(1, 1000) g
                RETURNING "Id"
            ), numbered AS (
                SELECT "Id", row_number() OVER (ORDER BY "Id")::int AS g FROM created
            ), subscribed AS (
                INSERT INTO tenant_subscriptions ("Id", "TenantId", "PlanId", "Status", "StartsAt", "EndsAt", "StorageLimitOverrideKind", "CreatedAt", "UpdatedAt")
                SELECT gen_random_uuid(), "Id", @plan, 1, now() - interval '30 days', NULL, 0, now(), now()
                FROM numbered WHERE g <= 995
                RETURNING "TenantId"
            )
            INSERT INTO tenant_storage_usage ("TenantId", "UsedBytes", "ReservedBytes", "CalculatedAt", "AccountingMode", "PolicyId", "PolicyVersion", "PackageEnforced", "Revision")
            SELECT n."Id", (n.g % 110) * 10000000, 0, now(), 1, '14e8fce9-11ed-47a9-aa04-b6ead7a8cd3d', 1, true, 1
            FROM numbered n JOIN subscribed s ON s."TenantId" = n."Id";
            """, connection) { CommandTimeout = 300 };
        seed.Parameters.AddWithValue("plan", planId.Value);
        await seed.ExecuteNonQueryAsync();
    }

    private static async Task SeedCopiesAsync(QuotaWorld quota)
    {
        var agent = await quota.AgentAsync(5 * QuotaWorld.Gb);
        var job = await quota.JobAsync(agent);
        await quota.PublishAsync(quota.RunStore(), agent, job, 1000000, [ReplicaSpec.Central], BackupStoreHarness.T0);
        var admin = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.GetAdministrativeConnectionString())
        {
            Database = new NpgsqlConnectionStringBuilder(quota.Database.ConnectionString).Database,
            Username = PostgreSqlFixture.OwnerRole,
            Password = PostgreSqlFixture.OwnerPassword
        }.ConnectionString;
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var copy = new NpgsqlCommand("""
            SELECT set_config('app.platform_operation', 'on', false);
            INSERT INTO backup_replicas ("Id", "TenantId", "ArtifactId", "StorageProvider", "Status", "StorageTarget", "ExecutionLocation",
                "StorageConnectionId", "Key", "SizeBytes", "Checksum", "ChecksumAlgorithm", "VerificationState", "VerificationMethod", "CreatedAt", "DeleteAttempts")
            SELECT gen_random_uuid(), r."TenantId", r."ArtifactId", r."StorageProvider", 'Available', 'central/managed/' || g::text || '/backup.bak',
                r."ExecutionLocation", r."StorageConnectionId", 'key/' || g::text, r."SizeBytes", r."Checksum", r."ChecksumAlgorithm",
                'Unverified', 'None', now(), 0
            FROM backup_replicas r CROSS JOIN generate_series(1, 99999) g
            WHERE r."TenantId" = @tenant LIMIT 100000;
            ANALYZE;
            """, connection) { CommandTimeout = 300 };
        copy.Parameters.AddWithValue("tenant", agent.TenantId.Value);
        await copy.ExecuteNonQueryAsync();
    }
}
