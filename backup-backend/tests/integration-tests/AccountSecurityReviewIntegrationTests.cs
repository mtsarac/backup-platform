using System.Net;
using BackupPlatform.Api.Security;
using BackupPlatform.Identity;
using BackupPlatform.Infrastructure.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class AccountSecurityReviewIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string NewPassword = "correct-horse-battery-staple-2026";

    [Fact]
    public async Task ChangingThePasswordEndsEveryOtherSessionAndKeepsTheCurrentOne()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();
        var current = await world.SignInAsync(account);
        var other = await world.SignInAsync(account);

        using var change = await current.SendAsync(HttpMethod.Post, "/api/auth/change-password", new { currentPassword = account.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        using var kept = await current.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Single(AgentWorld.ReadJson(kept).EnumerateArray());
        using var ended = await other.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
    }

    [Fact]
    public async Task ChangePasswordThrottlesRepeatedWrongCurrentPasswords()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();
        var session = await world.SignInAsync(account);

        for (var attempt = 0; attempt < LoginThrottle.MaxFailures; attempt++)
        {
            using var wrong = await session.SendAsync(HttpMethod.Post, "/api/auth/change-password", new { currentPassword = "wrong-password-value", newPassword = NewPassword });
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }
        using var locked = await session.SendAsync(HttpMethod.Post, "/api/auth/change-password", new { currentPassword = account.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.True(locked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task SessionWaitingForItsSecondFactorCannotChangeThePassword()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var account = await world.SeedUserAsync();
        var session = await world.SignInAsync(account);
        await using var db = fixture.CreatePlatformContext();
        var stored = await db.UserSessions.SingleAsync(row => row.UserId == account.UserId);
        await new PostgreSqlIdentityStore(fixture.Options).SetSessionStateAsync(stored.Id, account.UserId, SessionAuthenticationState.SecondFactorPending, default);

        using var change = await session.SendAsync(HttpMethod.Post, "/api/auth/change-password", new { currentPassword = account.Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);

        var fresh = new BrowserSession(world.Factory.CreateBrowser());
        using var login = await fresh.SendAsync(HttpMethod.Post, "/api/auth/login", new { loginIdentifier = account.Identifier, password = account.Password });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    [Fact]
    public async Task IpThrottleCoversTheWholeIpv6PrefixOfTheClient()
    {
        var throttle = new LoginThrottle(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(fixture.ConnectionString).Options, new MutableClock());
        var prefix = $"2001:db8:{Random.Shared.Next(1, 0xffff):x}:{Random.Shared.Next(1, 0xffff):x}";
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
            await throttle.FailedAsync("login", null, $"{prefix}::{i + 1:x}", default);
        Assert.Null(await throttle.RetryAfterAsync("login", null, "2001:db8:0:1::1", default));
        Assert.NotNull(await throttle.RetryAfterAsync("login", null, $"{prefix}:aaaa:bbbb:cccc:dddd", default));
    }
}
