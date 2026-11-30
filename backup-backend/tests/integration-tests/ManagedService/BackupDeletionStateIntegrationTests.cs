using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests.ManagedService;

public sealed class BackupDeletionStateIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlineIsPersistedAtAssignmentVisibleAfterExpiryAndClearedOnRenewal(bool shortGrace)
    {
        var configuration = shortGrace ? new Dictionary<string, string?> { ["ManagedService:BackupDeletion:GracePeriod"] = "00:05:00" } : null;
        await using var world = await AgentWorld.CreateAsync(fixture, configuration: configuration);
        var admin = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var tenant = await world.AddTenantAsync();
        var member = await world.SeedUserAsync();
        await world.GrantAsync(tenant, member);
        var customer = await world.SignInAsync(member);
        var plan = await CreatePlanAsync(admin);
        var end = world.Clock.GetUtcNow().AddMinutes(1);
        var expected = end.Add(shortGrace ? TimeSpan.FromMinutes(5) : TimeSpan.FromDays(90));
        var adminPath = $"/api/platform/tenants/{tenant.Id.Value}/backup-deletion";
        var tenantPath = $"/api/tenants/{tenant.Id.Value}/backup-deletion";

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, SubscriptionPath(tenant.Id.Value), new { planId = plan, endsAt = end.ToOffset(TimeSpan.FromHours(3)) })).Status);
        await using (var context = fixture.CreatePlatformContext())
        {
            var saved = await context.Tenants.AsNoTracking().SingleAsync(row => row.Id == tenant.Id);
            Assert.Equal(expected, saved.BackupDeletionDeadline);
        }
        Assert.Equal(JsonValueKind.Null, (await CallAsync(customer, HttpMethod.Get, tenantPath)).Json.GetProperty("deadline").ValueKind);
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var tenantState = await CallAsync(customer, HttpMethod.Get, tenantPath);
        var adminState = await CallAsync(admin, HttpMethod.Get, adminPath);
        Assert.Equal(expected, tenantState.Json.GetProperty("deadline").GetDateTimeOffset());
        Assert.Equal(expected, adminState.Json.GetProperty("deadline").GetDateTimeOffset());
        Assert.False(tenantState.Json.GetProperty("paused").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, SubscriptionPath(tenant.Id.Value), new { planId = plan })).Status);
        Assert.Equal(JsonValueKind.Null, (await CallAsync(customer, HttpMethod.Get, tenantPath)).Json.GetProperty("deadline").ValueKind);
        await using var verify = fixture.CreatePlatformContext();
        Assert.Null((await verify.Tenants.AsNoTracking().SingleAsync(row => row.Id == tenant.Id)).BackupDeletionDeadline);
    }

    [Fact]
    public async Task OnlyPlatformAdminCanPauseAndResumeAndEachChangeIsAudited()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(account);
        var tenant = await world.AddTenantAsync();
        var member = await world.SeedUserAsync();
        await world.GrantAsync(tenant, member);
        var customer = await world.SignInAsync(member);
        var path = $"/api/platform/tenants/{tenant.Id.Value}/backup-deletion";
        var tenantPath = $"/api/tenants/{tenant.Id.Value}/backup-deletion";

        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(customer, HttpMethod.Put, path, new { paused = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(admin, HttpMethod.Put, path, new { })).Status);
        Assert.True((await CallAsync(admin, HttpMethod.Put, path, new { paused = true })).Json.GetProperty("paused").GetBoolean());
        Assert.True((await CallAsync(customer, HttpMethod.Get, tenantPath)).Json.GetProperty("paused").GetBoolean());
        await CallAsync(admin, HttpMethod.Put, path, new { paused = true });
        Assert.False((await CallAsync(admin, HttpMethod.Put, path, new { paused = false })).Json.GetProperty("paused").GetBoolean());
        Assert.False((await CallAsync(customer, HttpMethod.Get, tenantPath)).Json.GetProperty("paused").GetBoolean());
        var audit = await AuditOfTenantAsync(fixture, tenant.Id);
        Assert.Equal(new[] { "backup_deletion.paused", "backup_deletion.resumed" }, audit.Select(row => row.Action).OrderBy(action => action).ToArray());
        Assert.All(audit, row => Assert.Equal(account.UserId, row.ActorUserId));
    }
}
