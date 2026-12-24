using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BackupPlatform.Application.Identity;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Identity;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class PasswordPolicyAndForcedChangeIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData("short12", false, "password_too_short")]
    [InlineData("eightchr", true, null)]
    [InlineData("validlowercase123", true, null)]
    [InlineData("password", false, "password_common_or_breached")]
    [InlineData("12345678", false, "password_common_or_breached")]
    [InlineData("password1234", false, "password_common_or_breached")]
    [InlineData("qwertyuiop12", false, "password_common_or_breached")]
    [InlineData("backupplatform", false, "password_common_or_breached")]
    [InlineData("correct-horse-battery-staple-2026", true, null)]
    public void PasswordPolicy_BoundaryAndBreachedListValidation(string password, bool expectedValid, string? expectedReason)
    {
        var valid = PasswordPolicy.Validate(password, out var reason);
        Assert.Equal(expectedValid, valid);
        Assert.Equal(expectedReason, reason);
    }

    [Fact]
    public async Task InitialPassword_ForcesChangeAtFirstSignIn_RestrictedSessionCannotReachApis()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);

        var username = $"user_{Guid.NewGuid():N}"[..16];
        var initialPassword = "Initial-Password-123!";
        using var userResp = await admin.SendAsync(HttpMethod.Post, "/api/platform/users", new
        {
            username,
            email = $"{username}@example.com",
            displayName = "Forced Change User",
            password = initialPassword,
            role = "PlatformAdmin",
            tenantIds = Array.Empty<Guid>()
        });
        Assert.Equal(HttpStatusCode.Created, userResp.StatusCode);
        var createdUser = AgentWorld.ReadJson(userResp);
        var userId = createdUser.GetProperty("userId").GetGuid();

        var userSession = new BrowserSession(world.Factory.CreateBrowser());
        using var loginResp = await userSession.SendAsync(HttpMethod.Post, "/api/auth/login", new
        {
            loginIdentifier = username,
            password = initialPassword
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginJson = AgentWorld.ReadJson(loginResp);
        Assert.True(loginJson.GetProperty("passwordChangeRequired").GetBoolean());

        using var platformResp = await userSession.GetAsync("/api/platform/summary");
        Assert.Equal(HttpStatusCode.Forbidden, platformResp.StatusCode);

        using var sessionsResp = await userSession.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Forbidden, sessionsResp.StatusCode);

        using var samePasswordResp = await userSession.SendAsync(HttpMethod.Post, "/api/auth/change-password", new
        {
            currentPassword = initialPassword,
            newPassword = initialPassword
        });
        Assert.Equal(HttpStatusCode.BadRequest, samePasswordResp.StatusCode);
        Assert.Equal("password_same_as_current", AgentWorld.ReadJson(samePasswordResp).GetProperty("error").GetString());

        using var breachedResp = await userSession.SendAsync(HttpMethod.Post, "/api/auth/change-password", new
        {
            currentPassword = initialPassword,
            newPassword = "password1234"
        });
        Assert.Equal(HttpStatusCode.BadRequest, breachedResp.StatusCode);
        Assert.Equal("password_common_or_breached", AgentWorld.ReadJson(breachedResp).GetProperty("error").GetString());

        var newPassword = "New-Secure-Password-2026!";
        using var changeResp = await userSession.SendAsync(HttpMethod.Post, "/api/auth/change-password", new
        {
            currentPassword = initialPassword,
            newPassword = newPassword
        });
        Assert.Equal(HttpStatusCode.OK, changeResp.StatusCode);

        using var promotedSummary = await userSession.GetAsync("/api/platform/summary");
        Assert.Equal(HttpStatusCode.OK, promotedSummary.StatusCode);

        await using var context = fixture.CreatePlatformContext();
        var audit = await context.AuditEvents
            .Where(e => e.Action == "user.password_changed" && e.ActorUserId == new UserId(userId))
            .FirstOrDefaultAsync();
        Assert.NotNull(audit);
        Assert.DoesNotContain(initialPassword, audit.DetailsJson);
        Assert.DoesNotContain(newPassword, audit.DetailsJson);
    }

    [Fact]
    public async Task CreateUser_WithoutEmail_ValidPassword_Accepted_EmailNull()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);

        var username = $"noemail_{Guid.NewGuid():N}"[..16];
        using var resp = await admin.SendAsync(HttpMethod.Post, "/api/platform/users", new
        {
            username,
            email = "",
            displayName = "No Email User",
            password = "whatever-1",
            role = "PlatformAdmin",
            tenantIds = Array.Empty<Guid>()
        });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        Assert.Equal(JsonValueKind.Null, AgentWorld.ReadJson(resp).GetProperty("email").ValueKind);
    }

    [Fact]
    public async Task CreateUser_WithWeakPassword_IsRefusedWithThePolicyFieldError()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);

        using var resp = await admin.SendAsync(HttpMethod.Post, "/api/platform/users", new
        {
            username = $"weak_{Guid.NewGuid():N}"[..16],
            email = "",
            displayName = "Weak Password User",
            password = "short",
            role = "PlatformAdmin",
            tenantIds = Array.Empty<Guid>()
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = AgentWorld.ReadJson(resp);
        Assert.Equal("password", body.GetProperty("field").GetString());
        Assert.Equal("password_too_short", body.GetProperty("code").GetString());

        using var tempResp = await admin.SendAsync(HttpMethod.Post, $"/api/platform/users/{adminAccount.UserId.Value}/temporary-password", new
        {
            temporaryPassword = "short"
        });
        Assert.Equal(HttpStatusCode.BadRequest, tempResp.StatusCode);
        var tempBody = AgentWorld.ReadJson(tempResp);
        Assert.Equal("temporaryPassword", tempBody.GetProperty("field").GetString());
        Assert.Equal("password_too_short", tempBody.GetProperty("code").GetString());
    }

    [Fact]
    public async Task TemporaryPassword_RevokesActiveSessions_ForcesChangeAtNextSignIn_Audited()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var adminAccount = await world.SeedUserAsync(platformAdmin: true);
        var admin = await world.SignInAsync(adminAccount);

        var targetAccount = await world.SeedUserAsync(platformAdmin: true);
        var targetSession = await world.SignInAsync(targetAccount);

        using var initialMe = await targetSession.GetAsync("/api/platform/summary");
        Assert.Equal(HttpStatusCode.OK, initialMe.StatusCode);

        var tempPassword = "Temporary-Password-456!";
        using var tempResp = await admin.SendAsync(HttpMethod.Post, $"/api/platform/users/{targetAccount.UserId.Value}/temporary-password", new
        {
            temporaryPassword = tempPassword
        });
        Assert.Equal(HttpStatusCode.OK, tempResp.StatusCode);

        using var revokedReq = await targetSession.GetAsync("/api/platform/summary");
        Assert.True(revokedReq.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        var newSession = new BrowserSession(world.Factory.CreateBrowser());
        using var loginResp = await newSession.SendAsync(HttpMethod.Post, "/api/auth/login", new
        {
            loginIdentifier = targetAccount.Identifier,
            password = tempPassword
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginJson = AgentWorld.ReadJson(loginResp);
        Assert.True(loginJson.GetProperty("passwordChangeRequired").GetBoolean());

        await using var context = fixture.CreatePlatformContext();
        var tempAudit = await context.AuditEvents
            .Where(e => e.Action == "user.temporary_password_assigned" && e.ActorUserId == adminAccount.UserId)
            .FirstOrDefaultAsync();
        Assert.NotNull(tempAudit);
        Assert.Equal(AuditActorKind.PlatformAdmin, tempAudit.ActorKind);
        Assert.DoesNotContain(tempPassword, tempAudit.DetailsJson);
    }
}
