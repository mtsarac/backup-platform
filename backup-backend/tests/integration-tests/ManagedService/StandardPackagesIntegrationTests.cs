using System.Net;
using System.Text.Json;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Infrastructure.Persistence.Migrations;
using BackupPlatform.ManagedService.Administration;
using Microsoft.EntityFrameworkCore;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests.ManagedService;

public sealed class StandardPackagesIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly (string Name, long Bytes)[] Standard =
        [("1 GB", 1_000_000_000L), ("2 GB", 2_000_000_000L), ("5 GB", 5_000_000_000L), ("20 GB", 20_000_000_000L), ("50 GB", 50_000_000_000L)];

    private static async Task<List<(string Name, long Bytes)>> StandardPlansAsync(BrowserSession admin)
    {
        var list = await CallAsync(admin, HttpMethod.Get, "/api/platform/plans?pageSize=100");
        Assert.Equal(HttpStatusCode.OK, list.Status);
        return [.. list.Json.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("storageLimitBytes").ValueKind == JsonValueKind.Number)
            .Select(item => (Name: item.GetProperty("name").GetString()!, Bytes: item.GetProperty("storageLimitBytes").GetInt64()))
            .Where(plan => Standard.Any(known => known.Name == plan.Name)).OrderBy(plan => plan.Bytes)];
    }

    [Fact]
    public async Task TheFiveStandardPackagesExistAfterAFreshDeploymentAndAnUpgradeRestoresTheirExactLimits()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        Assert.Equal(Standard, await StandardPlansAsync(admin));

        // An upgraded deployment: two packages missing, one with a wrong limit. The migration statement repairs exactly that and is repeatable.
        // Renamed rather than deleted: a subscription of another test may reference them.
        await using (var context = fixture.CreatePlatformContext())
        {
            var fiveId = await context.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM plans WHERE \"NormalizedName\" = '5 gb'").SingleAsync();
            await context.Database.ExecuteSqlRawAsync("UPDATE plans SET \"Name\" = 'retired ' || \"Name\", \"NormalizedName\" = 'retired ' || \"NormalizedName\" WHERE \"NormalizedName\" IN ('2 gb', '50 gb'); UPDATE plans SET \"StorageLimitBytes\" = 5 WHERE \"NormalizedName\" = '5 gb'");
            Assert.Equal(3, (await StandardPlansAsync(admin)).Count);
            await context.Database.ExecuteSqlRawAsync(StandardStoragePlans.SeedSql);
            await context.Database.ExecuteSqlRawAsync(StandardStoragePlans.SeedSql);
            Assert.Equal(fiveId, await context.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM plans WHERE \"NormalizedName\" = '5 gb'").SingleAsync());
        }
        Assert.Equal(Standard, await StandardPlansAsync(admin));
    }

    [Fact]
    public async Task AdminAssignsChangesAndRemovesAStandardPackageAndEachStepIsAuditedAndDecidesTheNextRun()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(account);
        var tenant = await world.AddTenantAsync();
        var plans = (await CallAsync(admin, HttpMethod.Get, "/api/platform/plans?pageSize=100")).Json.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("name").GetString()!, item => item.GetProperty("planId").GetGuid());
        var path = SubscriptionPath(tenant.Id.Value);
        var quota = $"/api/platform/tenants/{tenant.Id.Value}/quota";

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, path, new { planId = plans["2 GB"] })).Status);
        var two = (await CallAsync(admin, HttpMethod.Get, quota)).Json;
        Assert.Equal((2_000_000_000L, true), (two.GetProperty("limitBytes").GetInt64(), two.GetProperty("newBackupsAllowed").GetBoolean()));

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, path, new { planId = plans["50 GB"] })).Status);
        Assert.Equal(50_000_000_000L, (await CallAsync(admin, HttpMethod.Get, quota)).Json.GetProperty("limitBytes").GetInt64());

        var removed = await CallAsync(admin, HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.OK, removed.Status);
        Assert.Equal("Expired", removed.Json.GetProperty("status").GetString());
        var after = (await CallAsync(admin, HttpMethod.Get, quota)).Json;
        Assert.Equal((false, "subscription_required"), (after.GetProperty("newBackupsAllowed").GetBoolean(), after.GetProperty("denialCode").GetString()));
        Assert.NotEqual(JsonValueKind.Null, (await CallAsync(admin, HttpMethod.Get, $"/api/platform/tenants/{tenant.Id.Value}/backup-deletion")).Json.GetProperty("deadline").ValueKind);
        var again = await CallAsync(admin, HttpMethod.Delete, path);
        Assert.Equal((HttpStatusCode.NotFound, "subscription_not_found"), (again.Status, again.Error));

        // A package assigned after removal admits again.
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, path, new { planId = plans["1 GB"] })).Status);
        Assert.True((await CallAsync(admin, HttpMethod.Get, quota)).Json.GetProperty("newBackupsAllowed").GetBoolean());

        await using var context = fixture.CreatePlatformContext();
        var actions = await context.AuditEvents.Where(row => row.TenantId == tenant.Id && row.ActorUserId == account.UserId).Select(row => row.Action).ToListAsync();
        Assert.Equal(
            [ManagedServiceAuditActions.SubscriptionAssigned, ManagedServiceAuditActions.SubscriptionChanged, ManagedServiceAuditActions.SubscriptionRemoved, ManagedServiceAuditActions.SubscriptionAssigned],
            actions.Where(action => action.StartsWith("subscription.", StringComparison.Ordinal)));
    }
}
