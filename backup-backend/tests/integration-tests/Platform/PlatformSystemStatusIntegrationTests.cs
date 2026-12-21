using System.Net;
using System.Text.Json;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformSystemStatusIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private const string StatusPath = "/api/platform/system-status";

    private static async Task<BrowserSession> PlatformAdminAsync(AgentWorld world) =>
        await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));

    private static async Task<JsonElement> StatusAsync(BrowserSession admin)
    {
        using var response = await admin.GetAsync(StatusPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return AgentWorld.ReadJson(response);
    }

    private static async Task<(PostgreSqlFixture Fixture, AgentWorld World, BrowserSession Admin)> IsolatedWorldAsync(
        MutableClock clock, IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var isolated = new PostgreSqlFixture();
        await isolated.InitializeAsync();
        var world = await AgentWorld.CreateAsync(isolated, clock: clock, configuration: configuration);
        return (isolated, world, await PlatformAdminAsync(world));
    }

    [Fact]
    public async Task AreasAppearWithCapacityStateAndSharedVolumeMarker()
    {
        var root = Directory.CreateTempSubdirectory("bp-status-").FullName;
        try
        {
            await using var world = await AgentWorld.CreateAsync(fixture);
            var admin = await PlatformAdminAsync(world);
            var firstId = await world.SeedStorageAreaAsync(NewDirectory(root, "first"));

            var first = Single(await StatusAsync(admin), firstId);
            Assert.False(first.GetProperty("sharedVolume").GetBoolean());
            Assert.True(first.GetProperty("enabled").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("state").GetString()));
            var capacity = first.GetProperty("capacity");
            Assert.True(capacity.GetProperty("available").GetBoolean());
            Assert.True(capacity.GetProperty("totalBytes").GetInt64() > 0);
            Assert.True(capacity.GetProperty("freeBytes").GetInt64() > 0);

            var secondId = await world.SeedStorageAreaAsync(NewDirectory(root, "second"));
            var document = await StatusAsync(admin);
            Assert.True(Single(document, firstId).GetProperty("sharedVolume").GetBoolean());
            Assert.True(Single(document, secondId).GetProperty("sharedVolume").GetBoolean());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OnlyPlatformAdminCanReadTheDocument()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var admin = await PlatformAdminAsync(world);

        using var anonymous = await world.Anonymous.GetAsync(StatusPath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var setup = await world.CreateTenantAsync();
        using var tenantAdmin = await setup.Admin.GetAsync(StatusPath);
        Assert.Equal(HttpStatusCode.Forbidden, tenantAdmin.StatusCode);

        await StatusAsync(admin);
    }

    [Fact]
    public async Task SilentAgentsCountOnlyEligibleHeartbeatsAtOrPastTheThreshold()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock);
        await using var _ = isolated;
        await using var __ = world;
        var setup = await world.CreateTenantAsync();
        var older = await world.EnrollAsync(setup);
        var exact = await world.EnrollAsync(setup);
        var disabled = await world.EnrollAsync(setup);
        var revoked = await world.EnrollAsync(setup);
        var resumed = await world.EnrollAsync(setup);
        await world.EnrollAsync(setup);

        using (var heartbeat = await world.HeartbeatAsync(older)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        clock.Advance(TimeSpan.FromMinutes(1));
        foreach (var agent in new[] { exact, disabled, revoked, resumed })
        {
            using var heartbeat = await world.HeartbeatAsync(agent);
            Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        }
        using (var revoke = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/agents/{revoked.AgentId}/revoke"))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }
        await using (var context = isolated.CreatePlatformContext())
        {
            (await context.Agents.SingleAsync(row => row.Id == new AgentId(disabled.AgentId))).Disable();
            await context.SaveChangesAsync();
        }

        clock.Advance(TimeSpan.FromMinutes(15));
        using (var heartbeat = await world.HeartbeatAsync(resumed)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);

        var agents = (await StatusAsync(admin)).GetProperty("agents");
        Assert.Equal(15, agents.GetProperty("silentThresholdMinutes").GetInt32());
        Assert.Equal(2, agents.GetProperty("silent").GetInt32());

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, (await StatusAsync(admin)).GetProperty("agents").GetProperty("silent").GetInt32());
    }

    [Fact]
    public async Task SilentThresholdIsConfigurableAndComesFromTheDocument()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, new Dictionary<string, string?>
        {
            ["Monitoring:SilentAgentAfterMinutes"] = "30"
        });
        await using var _ = isolated;
        await using var __ = world;
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        using (var heartbeat = await world.HeartbeatAsync(agent)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);

        clock.Advance(TimeSpan.FromMinutes(29));
        var early = (await StatusAsync(admin)).GetProperty("agents");
        Assert.Equal(30, early.GetProperty("silentThresholdMinutes").GetInt32());
        Assert.Equal(0, early.GetProperty("silent").GetInt32());

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await StatusAsync(admin)).GetProperty("agents").GetProperty("silent").GetInt32());
    }

    [Fact]
    public async Task FailedRunCountMatchesThePlatformSummaryWindow()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock);
        await using var _ = isolated;
        await using var __ = world;
        var setup = await world.CreateTenantAsync();
        var agent = await world.EnrollAsync(setup);
        var now = clock.GetUtcNow();
        await SeedFailedRunAsync(isolated, setup, agent, now.AddHours(-1));
        await SeedFailedRunAsync(isolated, setup, agent, now.AddHours(-25));

        using var summaryResponse = await admin.GetAsync("/api/platform/summary");
        Assert.Equal(HttpStatusCode.OK, summaryResponse.StatusCode);
        var summary = AgentWorld.ReadJson(summaryResponse).GetProperty("failedRunsLast24Hours").GetInt64();
        Assert.Equal(1, summary);
        Assert.Equal(summary, (await StatusAsync(admin)).GetProperty("failedRunsLast24Hours").GetInt64());
    }

    private static string NewDirectory(string root, string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static JsonElement Single(JsonElement document, Guid areaId) =>
        document.GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetGuid() == areaId);

    private static async Task SeedFailedRunAsync(PostgreSqlFixture fixture, TenantSetup setup, EnrolledAgent agent, DateTimeOffset completedAt)
    {
        var agentId = new AgentId(agent.AgentId);
        var job = new BackupJob(Guid.NewGuid(), setup.Tenant.Id, "Database", agentId, BackupStoreHarness.Configuration(), completedAt.AddMinutes(-10));
        var token = Guid.NewGuid();
        var run = new BackupRun(Guid.NewGuid(), setup.Tenant.Id, job.Id, agentId, job.Configuration,
            Guid.NewGuid().ToString("N"), completedAt.AddMinutes(-5));
        run.QueueFirstAttempt(Guid.NewGuid(), completedAt.AddMinutes(-5));
        run.Claim(token, completedAt.AddMinutes(-4), TimeSpan.FromMinutes(10));
        run.Start(token, completedAt.AddMinutes(-3), "1.0", "1.0", "linux");
        run.Complete(token, completedAt, new BackupCompletion(BackupStatus.Failed, BackupFailureCodes.InternalError, null, []));

        await using var context = fixture.CreatePlatformContext();
        context.BackupJobs.Add(job);
        context.BackupRuns.Add(run);
        await context.SaveChangesAsync();
    }
}
