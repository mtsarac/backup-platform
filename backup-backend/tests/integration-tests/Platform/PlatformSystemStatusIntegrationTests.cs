using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        MutableClock clock, IReadOnlyDictionary<string, string?>? configuration = null, Action<IServiceCollection>? configureServices = null)
    {
        var isolated = new PostgreSqlFixture();
        await isolated.InitializeAsync();
        var world = await AgentWorld.CreateAsync(isolated, clock: clock, configuration: configuration, configureServices: configureServices);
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

    [Fact]
    public async Task No_public_https_endpoint_produces_no_certificate_line()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var admin = await PlatformAdminAsync(world);
        Assert.Equal(0, (await StatusAsync(admin)).GetProperty("certificates").GetArrayLength());
    }

    [Fact]
    public async Task A_closed_public_https_port_is_unreachable()
    {
        var clock = new MutableClock();
        var port = FreePort();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, new Dictionary<string, string?>
        {
            ["Monitoring:PublicHttps:Endpoint"] = $"https://127.0.0.1:{port}",
            ["Monitoring:PublicHttps:TimeoutSeconds"] = "2"
        });
        await using var _ = isolated;
        await using var __ = world;
        var entry = Assert.Single((await StatusAsync(admin)).GetProperty("certificates").EnumerateArray());
        Assert.Equal(PublicHttpsCertificateStates.Unreachable, entry.GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_silent_public_https_endpoint_times_out_as_unreachable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, new Dictionary<string, string?>
        {
            ["Monitoring:PublicHttps:Endpoint"] = $"https://127.0.0.1:{port}",
            ["Monitoring:PublicHttps:TimeoutSeconds"] = "1"
        });
        await using var _ = isolated;
        await using var __ = world;
        var entry = Assert.Single((await StatusAsync(admin)).GetProperty("certificates").EnumerateArray());
        Assert.Equal(PublicHttpsCertificateStates.Unreachable, entry.GetProperty("state").GetString());
        Assert.Equal(PublicHttpsCertificateObserver.TimeoutDetail, entry.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_certificate_that_fails_ordinary_validation_is_unreachable()
    {
        using var certificate = SelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        await using var server = TlsTestServer.Start(certificate);
        var (isolated, world, admin) = await IsolatedWorldAsync(new MutableClock(), new Dictionary<string, string?>
        {
            ["Monitoring:PublicHttps:Endpoint"] = $"https://127.0.0.1:{server.Port}",
            ["Monitoring:PublicHttps:TimeoutSeconds"] = "5"
        });
        await using var _ = isolated;
        await using var __ = world;
        var entry = Assert.Single((await StatusAsync(admin)).GetProperty("certificates").EnumerateArray());
        Assert.Equal(PublicHttpsCertificateStates.Unreachable, entry.GetProperty("state").GetString());
        Assert.Equal(PublicHttpsCertificateObserver.ValidationFailedDetail, entry.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task An_expired_certificate_is_reported_as_expired()
    {
        using var certificate = SelfSignedCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        await using var server = TlsTestServer.Start(certificate);
        var clock = new MutableClock();
        clock.Advance(TimeSpan.FromDays(40));
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, new Dictionary<string, string?>
        {
            ["Monitoring:PublicHttps:Endpoint"] = $"https://127.0.0.1:{server.Port}",
            ["Monitoring:PublicHttps:TimeoutSeconds"] = "5"
        });
        await using var _ = isolated;
        await using var __ = world;
        var entry = Assert.Single((await StatusAsync(admin)).GetProperty("certificates").EnumerateArray());
        Assert.Equal(PublicHttpsCertificateStates.Expired, entry.GetProperty("state").GetString());
        Assert.NotEqual(JsonValueKind.Null, entry.GetProperty("expiresAt").ValueKind);
    }

    [Theory]
    [InlineData(PublicHttpsCertificateStates.Valid)]
    [InlineData(PublicHttpsCertificateStates.Expiring)]
    [InlineData(PublicHttpsCertificateStates.Expired)]
    [InlineData(PublicHttpsCertificateStates.Unreachable)]
    [InlineData(PublicHttpsCertificateStates.Unknown)]
    public async Task Every_public_https_state_appears_as_its_own_certificate_line(string state)
    {
        var (isolated, world, admin) = await IsolatedWorldAsync(new MutableClock(), new Dictionary<string, string?>
        {
            ["Monitoring:PublicHttps:Endpoint"] = "https://public.example.com"
        }, services =>
        {
            services.RemoveAll<IPublicHttpsCertificateObserver>();
            services.AddSingleton<IPublicHttpsCertificateObserver>(new StubCertificateObserver(state));
        });
        await using var _ = isolated;
        await using var __ = world;
        var entry = Assert.Single((await StatusAsync(admin)).GetProperty("certificates").EnumerateArray());
        Assert.Equal(PublicHttpsCertificateObserver.Source, entry.GetProperty("source").GetString());
        Assert.Equal(state, entry.GetProperty("state").GetString());
        Assert.Equal(14, entry.GetProperty("warningDays").GetInt32());
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static X509Certificate2 SelfSignedCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    private sealed class StubCertificateObserver(string state) : IPublicHttpsCertificateObserver
    {
        public Task<SystemStatusCertificate> ObserveAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SystemStatusCertificate(PublicHttpsCertificateObserver.Source, state, "public.example.com", null, null, 14, null));
    }

    private sealed class TlsTestServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accept;

        private TlsTestServer(TcpListener listener, X509Certificate2 certificate)
        {
            _listener = listener;
            _certificate = certificate;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _accept = AcceptAsync();
        }

        public int Port { get; }

        public static TlsTestServer Start(X509Certificate2 certificate)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new TlsTestServer(listener, certificate);
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    return;
                }
                _ = HandleAsync(client);
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    await using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
                }
                catch (Exception exception) when (exception is IOException or AuthenticationException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            try
            {
                await _accept;
            }
            catch (OperationCanceledException)
            {
            }
            _stop.Dispose();
        }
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
