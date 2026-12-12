using System.Net;
using System.Text.Json;

namespace BackupPlatform.IntegrationTests;

public sealed class AccountDeletionGuardIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task LastPlatformAdmin_CannotRequestDeletion_UntilAnotherAdminExists()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var admin = await world.SeedUserAsync(platformAdmin: true);
        var session = await world.SignInAsync(admin);

        using var blocked = await session.SendAsync(HttpMethod.Post, "/api/me/deletion");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("last_platform_admin", await ErrorCode(blocked));

        await world.SeedUserAsync(platformAdmin: true);
        using var accepted = await session.SendAsync(HttpMethod.Post, "/api/me/deletion");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
    }

    [Fact]
    public async Task LastTenantAdmin_CannotRequestDeletion_UntilAnotherAdminExists()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var tenant = await world.AddTenantAsync();
        var admin = await world.SeedUserAsync();
        await world.GrantAsync(tenant, admin);
        var session = await world.SignInAsync(admin);

        using var blocked = await session.SendAsync(HttpMethod.Post, "/api/me/deletion");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("last_tenant_admin", await ErrorCode(blocked));

        var colleague = await world.SeedUserAsync();
        await world.GrantAsync(tenant, colleague);
        using var accepted = await session.SendAsync(HttpMethod.Post, "/api/me/deletion");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("error").GetString();
    }
}
