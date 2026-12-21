using System.Net;
using System.Text.Json;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.IntegrationTests.Monitoring;

public sealed class PlatformAlertSettingsIntegrationTests
{
    private const string SettingsPath = "/api/platform/alert-settings";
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
    public async Task A_platform_admin_reads_and_changes_alert_settings_and_the_change_is_audited()
    {
        var (isolated, world, account, admin) = await IsolatedWorldAsync();
        await using var _ = isolated;
        await using var __ = world;

        using (var initial = await admin.GetAsync(SettingsPath))
        {
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            var document = AgentWorld.ReadJson(initial);
            Assert.Equal((24, 20, true), (document.GetProperty("reminderHours").GetInt32(),
                document.GetProperty("hourlyCap").GetInt32(), document.GetProperty("recoveryNotificationsEnabled").GetBoolean()));
        }

        using (var changed = await admin.SendAsync(HttpMethod.Put, SettingsPath,
            new { reminderHours = 6, hourlyCap = 5, recoveryNotificationsEnabled = false }))
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            var document = AgentWorld.ReadJson(changed);
            Assert.Equal((6, 5, false), (document.GetProperty("reminderHours").GetInt32(),
                document.GetProperty("hourlyCap").GetInt32(), document.GetProperty("recoveryNotificationsEnabled").GetBoolean()));
        }

        await using (var context = isolated.CreatePlatformContext())
        {
            var audit = Assert.Single(await context.AuditEvents.AsNoTracking()
                .Where(item => item.Action == "platform_alert_settings.changed").ToListAsync());
            Assert.Equal((AuditActorKind.PlatformAdmin, account.UserId), (audit.ActorKind, audit.ActorUserId));
            Assert.Contains("hourlyCap", audit.DetailsJson);
        }

        using (var invalid = await admin.SendAsync(HttpMethod.Put, SettingsPath, new { reminderHours = -1 }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        var setup = await world.CreateTenantAsync();
        using (var forbidden = await setup.Admin.GetAsync(SettingsPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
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
