using System.Net;
using System.Net.Http.Json;
using BackupPlatform.Application.Identity;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class AccountDisableAndLastAdminGuardIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task DisableUser_RevokesSessionsImmediately_BlocksLoginAndApiRequests()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);

        var targetAccount = await world.SeedUserAsync(platformAdmin: true);
        var targetSession = await world.SignInAsync(targetAccount);

        using var before = await targetSession.GetAsync("/api/platform/summary");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using var disableResp = await admin.SendAsync(HttpMethod.Post, $"/api/platform/users/{targetAccount.UserId.Value}/disable", new
        {
            reason = "Security investigation"
        });
        Assert.Equal(HttpStatusCode.OK, disableResp.StatusCode);

        using var after = await targetSession.GetAsync("/api/platform/summary");
        Assert.True(after.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        var freshSession = new BrowserSession(world.Factory.CreateBrowser());
        using var loginResp = await freshSession.SendAsync(HttpMethod.Post, "/api/auth/login", new
        {
            loginIdentifier = targetAccount.Identifier,
            password = targetAccount.Password
        });
        Assert.Equal(HttpStatusCode.Unauthorized, loginResp.StatusCode);

        using var enableResp = await admin.SendAsync(HttpMethod.Post, $"/api/platform/users/{targetAccount.UserId.Value}/enable", new { });
        Assert.Equal(HttpStatusCode.OK, enableResp.StatusCode);

        var reenabledSession = await world.SignInAsync(targetAccount);
        using var reenabledSummary = await reenabledSession.GetAsync("/api/platform/summary");
        Assert.Equal(HttpStatusCode.OK, reenabledSummary.StatusCode);
    }

    [Fact]
    public async Task LastMembershipRemoval_AutoDisablesUserAdmin_ReAddingReenablesOnlyIfNoManualDisable()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);

        var tenant1 = await world.AddTenantAsync();
        var tenant2 = await world.AddTenantAsync();

        var userAccount = await world.SeedUserAsync(platformAdmin: false);
        await world.GrantAsync(tenant1, userAccount);
        await world.GrantAsync(tenant2, userAccount);

        var userSession = await world.SignInAsync(userAccount);

        using var remove1 = await admin.SendAsync(HttpMethod.Delete, $"/api/platform/tenants/{tenant1.Id.Value}/memberships/{userAccount.UserId.Value}");
        Assert.Equal(HttpStatusCode.NoContent, remove1.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
        {
            var u = await context.Users.SingleAsync(x => x.Id == userAccount.UserId);
            Assert.False(u.IsNoMembershipDisabled);
            Assert.False(u.IsDisabled);
        }

        using var remove2 = await admin.SendAsync(HttpMethod.Delete, $"/api/platform/tenants/{tenant2.Id.Value}/memberships/{userAccount.UserId.Value}");
        Assert.Equal(HttpStatusCode.NoContent, remove2.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
        {
            var u = await context.Users.SingleAsync(x => x.Id == userAccount.UserId);
            Assert.True(u.IsNoMembershipDisabled);
            Assert.True(u.IsDisabled);
        }

        using var checkAccess = await userSession.GetAsync("/api/me");
        Assert.True(checkAccess.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        using var addBack = await admin.SendAsync(HttpMethod.Post, $"/api/platform/tenants/{tenant1.Id.Value}/memberships", new
        {
            userId = userAccount.UserId.Value
        });
        Assert.Equal(HttpStatusCode.Created, addBack.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
        {
            var u = await context.Users.SingleAsync(x => x.Id == userAccount.UserId);
            Assert.False(u.IsNoMembershipDisabled);
            Assert.False(u.IsDisabled);
        }

        using var manualDisable = await admin.SendAsync(HttpMethod.Post, $"/api/platform/users/{userAccount.UserId.Value}/disable", new
        {
            reason = "Manual hold"
        });
        Assert.Equal(HttpStatusCode.OK, manualDisable.StatusCode);

        using var removeAgain = await admin.SendAsync(HttpMethod.Delete, $"/api/platform/tenants/{tenant1.Id.Value}/memberships/{userAccount.UserId.Value}");
        Assert.Equal(HttpStatusCode.NoContent, removeAgain.StatusCode);
        using var addAgain = await admin.SendAsync(HttpMethod.Post, $"/api/platform/tenants/{tenant1.Id.Value}/memberships", new
        {
            userId = userAccount.UserId.Value
        });
        Assert.Equal(HttpStatusCode.Created, addAgain.StatusCode);
        await using (var context = fixture.CreatePlatformContext())
        {
            var u = await context.Users.SingleAsync(x => x.Id == userAccount.UserId);
            Assert.False(u.IsNoMembershipDisabled);
            Assert.True(u.IsManuallyDisabled);
            Assert.True(u.IsDisabled);
        }
    }

    [Fact]
    public async Task LastPlatformAdminGuard_DisablingSoleAdminRefusedWithConflict()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var soleAdmin = await world.SeedUserAsync(platformAdmin: true);
        var adminSession = await world.SignInAsync(soleAdmin);

        using var resp = await adminSession.SendAsync(HttpMethod.Post, $"/api/platform/users/{soleAdmin.UserId.Value}/disable", new
        {
            reason = "Try disable only admin"
        });
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        Assert.Equal("last_platform_admin", AgentWorld.ReadJson(resp).GetProperty("error").GetString());
    }

    [Fact]
    public async Task LastPlatformAdminGuard_ConcurrentDisableRequests_LeaveAtLeastOneActive()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);

        await using (var context = fixture.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE users SET \"IsManuallyDisabled\" = true WHERE \"Role\" = {(int)UserRole.PlatformAdmin}");
        }
        var adminA = await world.SeedUserAsync(platformAdmin: true);
        var adminB = await world.SeedUserAsync(platformAdmin: true);

        var sessionA = await world.SignInAsync(adminA);
        var sessionB = await world.SignInAsync(adminB);

        var taskA = sessionA.SendAsync(HttpMethod.Post, $"/api/platform/users/{adminB.UserId.Value}/disable", new { reason = "Concurrent A->B" });
        var taskB = sessionB.SendAsync(HttpMethod.Post, $"/api/platform/users/{adminA.UserId.Value}/disable", new { reason = "Concurrent B->A" });
        var responses = await Task.WhenAll(taskA, taskB);
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            var rejected = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK);
            Assert.True(
                rejected.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized,
                $"Expected Conflict, Forbidden, or Unauthorized for the losing disable request, got {rejected.StatusCode}.");
            if (rejected.StatusCode == HttpStatusCode.Conflict)
            {
                Assert.Equal("last_platform_admin", AgentWorld.ReadJson(rejected).GetProperty("error").GetString());
            }
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await using var verifyContext = fixture.CreatePlatformContext();
        var activeAdmins = await verifyContext.Users.CountAsync(
            u => u.Role == UserRole.PlatformAdmin && !u.IsManuallyDisabled && !u.IsSecurityDisabled && !u.IsNoMembershipDisabled);
        Assert.Equal(1, activeAdmins);
    }
}
