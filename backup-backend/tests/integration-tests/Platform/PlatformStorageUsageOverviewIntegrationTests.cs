using System.Net;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.IntegrationTests.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformStorageUsageOverviewIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task OverviewListsOnlyWorkspacesThatNeedAttentionWithTheSameStateAsTheirDetail()
    {
        var settings = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Options = "-c statement_timeout=5000" };
        await using var world = await AgentWorld.CreateAsync(fixture, configureServices: services =>
        {
            services.RemoveAll<DbContextOptions<PlatformDbContext>>();
            services.AddSingleton(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(settings.ConnectionString).Options);
        });
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var quota = new QuotaWorld(fixture);
        var plan = await quota.PlanAsync(1000);
        var expected = new Dictionary<Guid, string>();
        foreach (var (used, reserved, state) in new (long, long, string?)[]
        {
            (0, 0, null), (799, 0, null), (750, 50, "Warning"), (899, 0, "Warning"),
            (899, 1, "Critical"), (999, 0, "Critical"), (999, 1, "OverQuota"), (long.MaxValue, 1, "OverQuota")
        })
        {
            var tenant = await world.AddTenantAsync();
            await quota.AssignAsync(tenant.Id, plan);
            await quota.Usage().GetUsageAsync(tenant.Id, default);
            await quota.CorruptUsageAsync(tenant.Id, used, reserved);
            if (state is not null) expected.Add(tenant.Id.Value, state);
        }

        var overview = await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?needsAttention=true");
        Assert.Equal(HttpStatusCode.OK, overview.Status);
        Assert.Equal(expected.Count, overview.Json.GetProperty("totalCount").GetInt64());
        var items = overview.Json.GetProperty("items").EnumerateArray().ToDictionary(row => row.GetProperty("tenantId").GetGuid());
        Assert.Equal(expected.Keys.Order(), items.Keys.Order());
        var largest = await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?needsAttention=true&sort=used&dir=desc&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, largest.Status);
        Assert.Equal(long.MaxValue, Assert.Single(largest.Json.GetProperty("items").EnumerateArray()).GetProperty("usedBytes").GetInt64());

        foreach (var (id, state) in expected)
        {
            var detail = await CallAsync(admin, HttpMethod.Get, $"/api/platform/tenants/{id}/quota");
            Assert.Equal(HttpStatusCode.OK, detail.Status);
            Assert.Equal(state, items[id].GetProperty("state").GetString());
            Assert.Equal(state, detail.Json.GetProperty("state").GetString());
        }
    }
}
