using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Api.Monitoring;
using BackupPlatform.Api.Security;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Tenancy;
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
    public async Task No_public_https_endpoint_produces_no_public_certificate_line()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var admin = await PlatformAdminAsync(world);
        var certificates = (await StatusAsync(admin)).GetProperty("certificates").EnumerateArray().ToList();
        Assert.DoesNotContain(certificates, entry => entry.GetProperty("source").GetString() == PublicHttpsCertificateObserver.Source);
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
        var entry = PublicHttpsEntry(await StatusAsync(admin));
        Assert.Equal(CertificateStates.Unreachable, entry.GetProperty("state").GetString());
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
        var entry = PublicHttpsEntry(await StatusAsync(admin));
        Assert.Equal(CertificateStates.Unreachable, entry.GetProperty("state").GetString());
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
        var entry = PublicHttpsEntry(await StatusAsync(admin));
        Assert.Equal(CertificateStates.Unreachable, entry.GetProperty("state").GetString());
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
        var entry = PublicHttpsEntry(await StatusAsync(admin));
        Assert.Equal(CertificateStates.Expired, entry.GetProperty("state").GetString());
        Assert.NotEqual(JsonValueKind.Null, entry.GetProperty("expiresAt").ValueKind);
    }

    [Theory]
    [InlineData(CertificateStates.Valid)]
    [InlineData(CertificateStates.Expiring)]
    [InlineData(CertificateStates.Expired)]
    [InlineData(CertificateStates.Unreachable)]
    [InlineData(CertificateStates.Unknown)]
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
        var entry = PublicHttpsEntry(await StatusAsync(admin));
        Assert.Equal(PublicHttpsCertificateObserver.Source, entry.GetProperty("source").GetString());
        Assert.Equal(state, entry.GetProperty("state").GetString());
        Assert.Equal(14, entry.GetProperty("warningDays").GetInt32());
    }

    [Fact]
    public async Task Agent_issuer_and_credential_entries_are_separate_with_their_own_thresholds()
    {
        var clock = new MutableClock();
        using var authorityKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=test-agent-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = issuerRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-5), clock.GetUtcNow().AddDays(20));
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, new Dictionary<string, string?>
        {
            ["Monitoring:AgentCertificateWarningDays"] = "30",
            ["Monitoring:IssuerCertificateWarningDays"] = "1"
        }, services => services.AddSingleton(new AgentCertificateAuthority(authority, clock, TimeSpan.FromDays(7))));
        await using var _ = isolated;
        await using var __ = world;
        await world.EnrollAsync(await world.CreateTenantAsync());

        var document = await StatusAsync(admin);

        var agent = Entry(document, CertificateSources.AgentMtls);
        Assert.Equal(30, agent.GetProperty("warningDays").GetInt32());
        Assert.Equal(CertificateStates.Valid, agent.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, agent.GetProperty("expiresAt").ValueKind);
        var issuer = Entry(document, CertificateSources.Issuer);
        Assert.Equal(1, issuer.GetProperty("warningDays").GetInt32());
        Assert.Equal(CertificateStates.Valid, issuer.GetProperty("state").GetString());
        Assert.Equal(authority.NotAfter.ToUniversalTime(), issuer.GetProperty("expiresAt").GetDateTimeOffset());
        var credential = Entry(document, CertificateSources.Credential);
        Assert.Equal(0, credential.GetProperty("warningDays").GetInt32());
        Assert.Equal(CertificateStates.Unknown, credential.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, credential.GetProperty("expiresAt").ValueKind);
    }

    [Fact]
    public async Task A_preexisting_agent_certificate_without_a_recorded_expiry_is_unknown_and_never_valid()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock);
        await using var _ = isolated;
        await using var __ = world;
        var agent = await world.EnrollAsync(await world.CreateTenantAsync());
        using (var heartbeat = await world.HeartbeatAsync(agent)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        await using (var context = isolated.CreatePlatformContext())
        {
            (await context.Agents.SingleAsync(row => row.Id == new AgentId(agent.AgentId))).BindCertificate();
            await context.SaveChangesAsync();
        }

        var entry = Entry(await StatusAsync(admin), CertificateSources.AgentMtls);

        Assert.Equal(CertificateStates.Unknown, entry.GetProperty("state").GetString());
        Assert.NotEqual(CertificateStates.Valid, entry.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("expiresAt").ValueKind);

        await SetCertificateAsync(isolated, agent.AgentId, clock.GetUtcNow().AddDays(-2), clock.GetUtcNow().AddDays(-1));

        entry = Entry(await StatusAsync(admin), CertificateSources.AgentMtls);
        Assert.Equal(CertificateStates.Unknown, entry.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("expiresAt").ValueKind);
        clock.Advance(TimeSpan.FromMinutes(16));

        var afterAdvance = await StatusAsync(admin);
        Assert.Equal(CertificateStates.Unknown, Entry(afterAdvance, CertificateSources.AgentMtls).GetProperty("state").GetString());
        Assert.Equal(1, afterAdvance.GetProperty("agents").GetProperty("silent").GetInt32());
    }

    [Fact]
    public async Task An_expired_agent_certificate_is_shown_and_its_agent_is_not_silent()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock);
        await using var _ = isolated;
        await using var __ = world;
        var setup = await world.CreateTenantAsync();
        var expired = await world.EnrollAsync(setup);
        var healthy = await world.EnrollAsync(setup);
        using (var first = await world.HeartbeatAsync(expired)) Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using (var second = await world.HeartbeatAsync(healthy)) Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        await SetCertificateAsync(isolated, expired.AgentId, clock.GetUtcNow().AddDays(-1), clock.GetUtcNow().AddDays(-10));
        await SetCertificateAsync(isolated, healthy.AgentId, clock.GetUtcNow().AddDays(30), clock.GetUtcNow().AddDays(-1));

        clock.Advance(TimeSpan.FromMinutes(16));
        var document = await StatusAsync(admin);

        var entry = Entry(document, CertificateSources.AgentMtls);
        Assert.Equal(CertificateStates.Expired, entry.GetProperty("state").GetString());
        Assert.Equal(1, entry.GetProperty("count").GetInt32());
        Assert.Equal(1, document.GetProperty("agents").GetProperty("silent").GetInt32());
    }

    [Fact]
    public async Task A_renewal_records_a_new_expiry_and_clears_the_agent_certificate_condition()
    {
        var clock = new MutableClock();
        using var authorityKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=test-agent-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = issuerRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-5), clock.GetUtcNow().AddDays(365));
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, null, services =>
            services.AddSingleton(new AgentCertificateAuthority(authority, clock, TimeSpan.FromDays(30))));
        await using var _ = isolated;
        await using var __ = world;
        var agent = await world.EnrollAsync(await world.CreateTenantAsync());
        using (var issued = await IssueCertificateAsync(world, agent))
            Assert.Equal(CertificateStates.Valid, Entry(await StatusAsync(admin), CertificateSources.AgentMtls).GetProperty("state").GetString());

        clock.Advance(TimeSpan.FromDays(25));
        admin = await PlatformAdminAsync(world);
        Assert.Equal(CertificateStates.Expiring, Entry(await StatusAsync(admin), CertificateSources.AgentMtls).GetProperty("state").GetString());

        var renewedAt = clock.GetUtcNow();
        var renewedExpiry = renewedAt.AddDays(30);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAgentRegistryStore>().RecordCertificateIssuedAsync(
                new TenantId(agent.TenantId), new AgentId(agent.AgentId), agent.CredentialId, "renewed", renewedExpiry, renewedAt, default);
        }

        var renewed = Entry(await StatusAsync(admin), CertificateSources.AgentMtls);
        Assert.Equal(CertificateStates.Valid, renewed.GetProperty("state").GetString());
        Assert.Equal(renewedExpiry, renewed.GetProperty("expiresAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_pending_credential_secret_expiry_is_shown_separately_from_the_certificate()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock);
        await using var _ = isolated;
        await using var __ = world;
        var agent = await world.EnrollAsync(await world.CreateTenantAsync());
        using (var rotate = await world.AgentCallAsync(HttpMethod.Post, "/api/agent/credential/rotate", agent.CredentialId, agent.Secret))
            Assert.True(rotate.StatusCode == HttpStatusCode.Created, $"{rotate.StatusCode}: {await rotate.Content.ReadAsStringAsync()}");

        var document = await StatusAsync(admin);
        var credential = Entry(document, CertificateSources.Credential);
        Assert.Equal(clock.GetUtcNow().AddHours(24), credential.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(CertificateStates.Valid, credential.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, Entry(document, CertificateSources.AgentMtls).GetProperty("expiresAt").ValueKind);

        clock.Advance(TimeSpan.FromHours(25));
        admin = await PlatformAdminAsync(world);

        Assert.Equal(CertificateStates.Unknown, Entry(await StatusAsync(admin), CertificateSources.Credential).GetProperty("state").GetString());
        await using (var scope = world.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PlatformAlertService>().SweepAsync(default);
        await using (var context = isolated.CreatePlatformContext())
            Assert.Empty(await context.PlatformAlertConditions.ToListAsync());
    }

    [Fact]
    public async Task An_active_agent_that_loses_its_credential_is_not_silent_and_raises_one_condition()
    {
        var clock = new MutableClock();
        var (isolated, world, admin) = await IsolatedWorldAsync(clock);
        await using var _ = isolated;
        await using var __ = world;
        var agent = await world.EnrollAsync(await world.CreateTenantAsync());
        using (var heartbeat = await world.HeartbeatAsync(agent)) Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);

        await using (var context = isolated.CreatePlatformContext())
        {
            (await context.AgentCredentials.SingleAsync(row => row.Id == agent.CredentialId))
                .Revoke(AgentCredentialRevocationReason.AgentRevoked, clock.GetUtcNow());
            await context.SaveChangesAsync();
        }

        clock.Advance(TimeSpan.FromMinutes(16));
        var document = await StatusAsync(admin);
        Assert.Equal(0, document.GetProperty("agents").GetProperty("silent").GetInt32());
        var credential = Entry(document, CertificateSources.Credential);
        Assert.Equal(CertificateStates.Unusable, credential.GetProperty("state").GetString());
        Assert.Equal(1, credential.GetProperty("count").GetInt32());

        await using (var scope = world.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PlatformAlertService>().SweepAsync(default);

        await using (var context = isolated.CreatePlatformContext())
        {
            var condition = Assert.Single(await context.PlatformAlertConditions.ToListAsync());
            Assert.Equal("certificate:agent_credential:expiry", condition.Key);
            Assert.Equal(PlatformAlertState.Active, condition.State);
            Assert.Equal(NotificationSeverity.Critical, condition.Severity);
        }
    }

    [Fact]
    public async Task A_first_certificate_enrolled_during_rotation_binds_only_when_confirmed()
    {
        var clock = new MutableClock();
        using var authorityKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=test-agent-ca", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = issuerRequest.CreateSelfSigned(clock.GetUtcNow().AddMinutes(-5), clock.GetUtcNow().AddDays(365));
        var (isolated, world, admin) = await IsolatedWorldAsync(clock, null, services =>
            services.AddSingleton(new AgentCertificateAuthority(authority, clock, TimeSpan.FromDays(7))));
        await using var _ = isolated;
        await using var __ = world;
        var agent = await world.EnrollAsync(await world.CreateTenantAsync());
        var pending = await world.BeginRotationAsync(agent.CredentialId, agent.Secret);
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=backup-agent", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        using (var enrolled = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", pending.CredentialId, pending.Secret, body: new { signingRequestPem = csr }))
            Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        Assert.False((await AgentRowAsync(isolated, agent.AgentId)).CertificateBound);

        using (var confirm = await world.AgentCallAsync(HttpMethod.Post, "/api/agent/credential/confirm", pending.CredentialId, pending.Secret))
            Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        var row = await AgentRowAsync(isolated, agent.AgentId);
        Assert.True(row.CertificateBound);
        Assert.NotNull(row.CertificateExpiresAt);
        using (var bearer = await world.AgentMeAsync(pending.CredentialId, pending.Secret))
            Assert.Equal(HttpStatusCode.Unauthorized, bearer.StatusCode);
        Assert.Equal(row.CertificateExpiresAt, Entry(await StatusAsync(admin), CertificateSources.AgentMtls).GetProperty("expiresAt").GetDateTimeOffset());
    }

    private static JsonElement Entry(JsonElement document, string source) =>
        document.GetProperty("certificates").EnumerateArray().Single(entry => entry.GetProperty("source").GetString() == source);

    private static JsonElement PublicHttpsEntry(JsonElement document) => Entry(document, PublicHttpsCertificateObserver.Source);

    private static async Task SetCertificateAsync(PostgreSqlFixture fixture, Guid agentId, DateTimeOffset expiresAt, DateTimeOffset recordedAt)
    {
        await using var context = fixture.CreatePlatformContext();
        var agent = await context.Agents.SingleAsync(row => row.Id == new AgentId(agentId));
        agent.BindCertificate();
        agent.RecordCertificate(expiresAt, recordedAt);
        await context.SaveChangesAsync();
    }

    private static async Task<Agent> AgentRowAsync(PostgreSqlFixture fixture, Guid agentId)
    {
        await using var context = fixture.CreatePlatformContext();
        return await context.Agents.AsNoTracking().SingleAsync(row => row.Id == new AgentId(agentId));
    }

    private static async Task<X509Certificate2> IssueCertificateAsync(AgentWorld world, EnrolledAgent agent)
    {
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=backup-agent", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        using var response = await world.SendAgentAsync(HttpMethod.Post, "/api/agent/certificate/enroll", agent.CredentialId, agent.Secret, body: new { signingRequestPem = csr });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return X509Certificate2.CreateFromPem(AgentWorld.ReadJson(response).GetProperty("certificatePem").GetString()!);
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
