using System.Net;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;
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
        var policyKey = $"overview-{Guid.NewGuid():N}";
        var policy = await CallAsync(admin, HttpMethod.Post, "/api/platform/quota-policies", new
        {
            key = policyKey, name = UniqueName("Policy"), accountingMode = "LogicalArtifactBytes",
            includedStorageScopes = new[] { new { kind = "all" } }, enforcementMode = "BlockNewBackups",
            warningThresholdPercent = 50, criticalThresholdPercent = 75, enabled = true
        });
        Assert.Equal(HttpStatusCode.Created, policy.Status);
        var customPlan = await quota.PlanAsync(1000, policyKey);
        var expected = new Dictionary<Guid, string>();
        var attention = new HashSet<Guid>();
        var seeded = new List<Guid>();

        async Task AddAsync(long used, long reserved, string? state, PlanId? assignedPlan = null,
            StorageLimitOverride? limitOverride = null, string? transition = null, bool subscribe = true)
        {
            var tenant = await world.AddTenantAsync();
            if (subscribe) await quota.AssignAsync(tenant.Id, assignedPlan ?? plan, limitOverride ?? StorageLimitOverride.None);
            if (transition == "expired")
            {
                await using var context = fixture.CreatePlatformContext();
                Assert.Equal(1, await context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE tenant_subscriptions SET \"StartsAt\" = now() - interval '2 days', \"EndsAt\" = now() - interval '1 day' WHERE \"TenantId\" = {tenant.Id.Value}"));
            }
            else if (transition == "suspended")
            {
                Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Post, SubscriptionPath(tenant.Id.Value, "/suspend"))).Status);
            }
            if (used >= 0)
            {
                await quota.Usage().GetUsageAsync(tenant.Id, default);
                await quota.CorruptUsageAsync(tenant.Id, used, reserved);
            }
            seeded.Add(tenant.Id.Value);
            if (state is not null)
            {
                expected.Add(tenant.Id.Value, state);
                if (state is "Warning" or "Critical" or "OverQuota") attention.Add(tenant.Id.Value);
            }
        }

        foreach (var (used, reserved, state) in new (long, long, string?)[]
        {
            (0, 0, null), (799, 0, null), (750, 50, "Warning"), (899, 0, "Warning"),
            (899, 1, "Critical"), (999, 0, "Critical"), (999, 1, "OverQuota"), (long.MaxValue, 1, "OverQuota")
        })
        {
            await AddAsync(used, reserved, state);
        }
        await AddAsync(100, 0, "OverQuota", transition: "expired");
        await AddAsync(500, 0, null, transition: "suspended");
        await AddAsync(170, 0, "Warning", limitOverride: StorageLimitOverride.Limited(200));
        await AddAsync(5000, 0, "Unlimited", limitOverride: StorageLimitOverride.Unlimited);
        await AddAsync(600, 0, "Warning", assignedPlan: customPlan);
        await AddAsync(750, 0, "Critical", assignedPlan: customPlan);
        await AddAsync(-1, 0, null, subscribe: false);

        var overview = await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?needsAttention=true&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, overview.Status);
        var items = overview.Json.GetProperty("items").EnumerateArray().ToDictionary(row => row.GetProperty("tenantId").GetGuid());
        Assert.Equal(attention.Count, overview.Json.GetProperty("totalCount").GetInt64());
        Assert.Equal(attention.Order(), items.Keys.Order());
        var largest = await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?needsAttention=true&sort=used&dir=desc&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, largest.Status);
        Assert.Equal(long.MaxValue, Assert.Single(largest.Json.GetProperty("items").EnumerateArray()).GetProperty("usedBytes").GetInt64());

        var full = await CallAsync(admin, HttpMethod.Get, "/api/platform/storage-usage?pageSize=100");
        Assert.Equal(HttpStatusCode.OK, full.Status);
        Assert.Equal(seeded.Count, full.Json.GetProperty("totalCount").GetInt64());
        var standing = full.Json.GetProperty("items").EnumerateArray().ToDictionary(row => row.GetProperty("tenantId").GetGuid());
        foreach (var id in seeded)
        {
            var listState = standing[id].GetProperty("state").GetString();
            if (listState is null) continue;
            var detail = await CallAsync(admin, HttpMethod.Get, $"/api/platform/tenants/{id}/quota");
            Assert.Equal(HttpStatusCode.OK, detail.Status);
            Assert.Equal(detail.Json.GetProperty("state").GetString(), listState);
            if (expected.TryGetValue(id, out var state))
            {
                Assert.Equal(state, detail.Json.GetProperty("state").GetString());
                if (attention.Contains(id)) Assert.Equal(state, items[id].GetProperty("state").GetString());
            }
        }
    }
}
