using System.Net;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.IntegrationTests;

public sealed class AccountDeletionIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task RequestDeletion_DisablesAccountAndRevokesSessions_AndPlatformAdminCanCancel()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var tenant = await world.AddTenantAsync();
        var account = await world.SeedUserAsync();
        await world.GrantAsync(tenant, account);
        var colleague = await world.SeedUserAsync();
        await world.GrantAsync(tenant, colleague);
        var session = await world.SignInAsync(account);

        using var before = await session.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using var request = await session.SendAsync(HttpMethod.Post, "/api/me/deletion");
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        using var after = await session.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);

        var freshSession = new BrowserSession(world.Factory.CreateBrowser());
        using var login = await freshSession.SendAsync(HttpMethod.Post, "/api/auth/login", new { loginIdentifier = account.Identifier, password = account.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);

        await using (var context = world.Database.CreatePlatformContext())
        {
            var user = await context.Users.SingleAsync(row => row.Id == account.UserId);
            Assert.NotNull(user.DeletionRequestedAt);
            Assert.True(user.IsDisabled);
            Assert.Empty(await context.UserSessions.Where(row => row.UserId == account.UserId).ToListAsync());
        }

        var platformAdmin = await world.SeedUserAsync(platformAdmin: true);
        var adminSession = await world.SignInAsync(platformAdmin);
        using var cancel = await adminSession.SendAsync(HttpMethod.Post, $"/api/platform/users/{account.UserId.Value}/deletion/cancel");
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);

        var restored = await world.SignInAsync(account);
        using var restoredAccess = await restored.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.OK, restoredAccess.StatusCode);
    }

    [Fact]
    public async Task ScheduledSweep_DeletesAccountAfterThirtyDays_AndKeepsPseudonymousAudit()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var tenant = await world.AddTenantAsync();
        var account = await world.SeedUserAsync();
        await world.GrantAsync(tenant, account);
        var session = await world.SignInAsync(account);
        var colleague = await world.SeedUserAsync();
        await world.GrantAsync(tenant, colleague);
        await using (var seed = world.Database.CreatePlatformContext())
        {
            seed.PasskeyCredentials.Add(new PasskeyCredential(Guid.NewGuid(), account.UserId, "Laptop", [1, 2, 3], [4, 5, 6], 0, null, world.Clock.GetUtcNow()));
            seed.TotpCredentials.Add(new TotpCredential(account.UserId, "encrypted-secret", world.Clock.GetUtcNow()));
            seed.RecoveryCodes.Add(new RecoveryCode(Guid.NewGuid(), account.UserId, "code-hash", world.Clock.GetUtcNow()));
            await seed.SaveChangesAsync();
        }

        using var request = await session.SendAsync(HttpMethod.Post, "/api/me/deletion");
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);

        await using var scope = world.Factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();

        var day29 = world.Clock.GetUtcNow().AddDays(29);
        Assert.Empty(await store.ListDueAccountDeletionsAsync(day29.AddDays(-AccountDeletionPolicy.GraceDays), CancellationToken.None));
        Assert.False(await store.DeleteDueAccountAsync(account.UserId, day29, CancellationToken.None));

        var day31 = world.Clock.GetUtcNow().AddDays(31);
        Assert.Contains(account.UserId, await store.ListDueAccountDeletionsAsync(day31.AddDays(-AccountDeletionPolicy.GraceDays), CancellationToken.None));
        Assert.True(await store.DeleteDueAccountAsync(account.UserId, day31, CancellationToken.None));

        await using var context = world.Database.CreatePlatformContext();
        Assert.False(await context.Users.AnyAsync(row => row.Id == account.UserId));
        Assert.False(await context.PasswordCredentials.AnyAsync(row => row.UserId == account.UserId));
        Assert.False(await context.PasskeyCredentials.AnyAsync(row => row.UserId == account.UserId));
        Assert.False(await context.TotpCredentials.AnyAsync(row => row.UserId == account.UserId));
        Assert.False(await context.RecoveryCodes.AnyAsync(row => row.UserId == account.UserId));
        Assert.False(await context.UserSessions.AnyAsync(row => row.UserId == account.UserId));
        Assert.True(await context.AuditEvents.AnyAsync(row => row.ActorUserId == account.UserId && row.Action == "user.deleted"));
    }
}
