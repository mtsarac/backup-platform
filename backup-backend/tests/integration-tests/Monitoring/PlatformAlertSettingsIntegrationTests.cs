using System.Net;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Domain.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.IntegrationTests.Monitoring;

public sealed class PlatformAlertSettingsIntegrationTests
{
    private const string StatusPath = "/api/platform/system-status";

    private static async Task<(PostgreSqlFixture Fixture, AgentWorld World, Account Account, BrowserSession Admin)> IsolatedWorldAsync(
        Action<IServiceCollection>? configure = null)
    {
        var isolated = new PostgreSqlFixture();
        await isolated.InitializeAsync();
        var world = await AgentWorld.CreateAsync(isolated, configureServices: configure);
        var account = await world.SeedUserAsync(platformAdmin: true);
        return (isolated, world, account, await world.SignInAsync(account));
    }

    [Fact]
    public async Task An_area_warning_appears_in_the_snapshot_without_a_delivery()
    {
        var (isolated, world, _, admin) = await IsolatedWorldAsync(services =>
        {
            services.RemoveAll<CentralStorageCapacityClient>();
            services.AddScoped(_ => new CentralStorageCapacityClient(new BackupStorageOptions(), queryCapacity: _ => (1000, 850, 150)));
        });
        await using var _ = isolated;
        await using var __ = world;
        var areaId = await world.SeedStorageAreaAsync();

        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformAlertService>().SweepAsync(default);
        }

        using var response = await admin.GetAsync(StatusPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var alert = Assert.Single(AgentWorld.ReadJson(response).GetProperty("alerts").EnumerateArray());
        Assert.Equal(("AreaCapacity", "Warning", "Active"), (alert.GetProperty("kind").GetString(),
            alert.GetProperty("severity").GetString(), alert.GetProperty("state").GetString()));
        Assert.Contains(areaId.ToString(), await AreaKeyAsync(isolated));

        await using var context = isolated.CreatePlatformContext();
        Assert.Equal(0, await context.PlatformAlertDeliveries.CountAsync());
    }

    [Fact]
    public async Task An_agent_silent_for_fifteen_minutes_raises_the_aggregate_alert()
    {
        var (isolated, world, _, admin) = await IsolatedWorldAsync();
        await using var _ = isolated;
        await using var __ = world;
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using (var heartbeat = await world.HeartbeatAsync(agent)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);

        world.Clock.Advance(TimeSpan.FromMinutes(14));
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformAlertService>().SweepAsync(default);
        }
        using (var early = await admin.GetAsync(StatusPath))
        {
            Assert.Empty(AgentWorld.ReadJson(early).GetProperty("alerts").EnumerateArray());
        }

        world.Clock.Advance(TimeSpan.FromMinutes(1));
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformAlertService>().SweepAsync(default);
        }
        using var response = await admin.GetAsync(StatusPath);
        var alert = Assert.Single(AgentWorld.ReadJson(response).GetProperty("alerts").EnumerateArray());
        Assert.Equal(("agents:silent", "Critical"), (alert.GetProperty("key").GetString(), alert.GetProperty("severity").GetString()));
    }

    private static async Task<string> AreaKeyAsync(PostgreSqlFixture fixture)
    {
        await using var context = fixture.CreatePlatformContext();
        var condition = await context.PlatformAlertConditions.AsNoTracking().SingleAsync();
        return condition.Key;
    }
}
