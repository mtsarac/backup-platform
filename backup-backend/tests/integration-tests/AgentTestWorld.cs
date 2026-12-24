using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using BackupPlatform.Agents.Enrollment;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BackupPlatform.Agents;
using BackupPlatform.Agents.Capabilities;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Api.Security;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

internal sealed class MutableClock(DateTimeOffset? start = null, bool live = false) : TimeProvider
{
    private DateTimeOffset _now = start ?? DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    public override DateTimeOffset GetUtcNow() => live ? DateTimeOffset.UtcNow : _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal sealed record Account(UserId UserId, string Identifier, string Password);

internal sealed record EnrolledAgent(Guid AgentId, Guid CredentialId, string Secret, Guid TenantId, Guid InstallationId);

internal sealed class BrowserSession(HttpClient client, PostgreSqlFixture? database = null)
{
    public HttpClient Client { get; } = client;

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool includeAntiforgery = true, IEnumerable<KeyValuePair<string, string>>? headers = null, CancellationToken cancellationToken = default, bool includeVersion = true)
    {
        using var request = new HttpRequestMessage(method, path);
        headers ??= method == HttpMethod.Post && path.EndsWith("/backup-jobs", StringComparison.Ordinal) ? [new("Idempotency-Key", Guid.NewGuid().ToString("N"))] : [];
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        if (method == HttpMethod.Put && includeVersion && database is not null)
        {
            var version = await LookupVersionAsync(path, cancellationToken);
            if (version is not null)
            {
                var node = JsonSerializer.SerializeToNode(body) as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
                node["version"] = version;
                body = node;
            }
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        if (method != HttpMethod.Get && includeAntiforgery)
        {
            using var tokenResponse = await Client.GetAsync("/api/auth/antiforgery");
            var token = AgentWorld.ReadJson(tokenResponse).GetProperty("requestToken").GetString()!;
            request.Headers.Add("X-CSRF-TOKEN", token);
        }
        return await Client.SendAsync(request, cancellationToken);
    }

    private async Task<string?> LookupVersionAsync(string path, CancellationToken cancellationToken)
    {
        var job = System.Text.RegularExpressions.Regex.Match(path, @"/(?:backup-jobs|upload-bandwidth/jobs)/([0-9a-fA-F-]{36})(?:/(?:plan|retention|profile))?$");
        var transport = job.Success ? null : System.Text.RegularExpressions.Regex.Match(path, @"/notification-transports/(email|sms)$");
        if (!job.Success && transport is not { Success: true }) return null;
        await using var connection = new NpgsqlConnection(database!.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var settings = new NpgsqlCommand("SELECT set_config('app.platform_operation', 'on', false)", connection);
        await settings.ExecuteScalarAsync(cancellationToken);
        await using var command = job.Success
            ? new NpgsqlCommand("SELECT xmin::text FROM backup_jobs WHERE \"Id\" = @id", connection)
            : new NpgsqlCommand("SELECT xmin::text FROM notification_transport_settings WHERE \"Key\" = @key", connection);
        command.Parameters.AddWithValue(job.Success ? "id" : "key", job.Success ? Guid.Parse(job.Groups[1].Value) : transport!.Groups[1].Value.ToLowerInvariant());
        return await command.ExecuteScalarAsync(cancellationToken) as string ?? (transport is not null ? "0" : null);
    }

    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path);
}

internal sealed class AgentWorld : IAsyncDisposable
{
    public static readonly Guid DefaultInstallation = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private AgentWorld(PostgreSqlFixture database, MutableClock clock, AuthApiFactory factory, X509Certificate2? certificate)
    {
        Database = database;
        Clock = clock;
        Factory = factory;
        Certificate = certificate;
        if (certificate is not null)
        {
            factory.UseKestrel();
            factory.StartServer();
            ServerAddress = new Uri(factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        }
        Anonymous = certificate is null ? factory.CreateReplayClient() : CreateTrustingClient(ServerAddress!, handleCookies: false);
    }

    public X509Certificate2? Certificate { get; }
    public Uri? ServerAddress { get; }

    public PostgreSqlFixture Database { get; }
    public MutableClock Clock { get; }
    public AuthApiFactory Factory { get; }
    public HttpClient Anonymous { get; }

    public static Task<AgentWorld> CreateAsync(
        PostgreSqlFixture database,
        AgentSecurityOptions? options = null,
        AgentConnectivityOptions? connectivity = null,
        AgentRateLimitOptions? limits = null,
        MutableClock? clock = null,
        bool kestrel = false,
        IReadOnlyDictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? configureServices = null)
    {
        clock ??= new MutableClock();
        var certificate = kestrel ? CreateSelfSignedCertificate() : null;
        return Task.FromResult(new AgentWorld(
            database, clock, new AuthApiFactory(database.ConnectionString, clock, options, connectivity, limits, certificate, configuration, configureServices), certificate));
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    public static HttpClient CreateTrustingClient(Uri address, bool handleCookies, System.Net.CookieContainer? cookies = null) => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        UseCookies = handleCookies,
        CookieContainer = cookies ?? new System.Net.CookieContainer(),
        AllowAutoRedirect = false
    })
    { BaseAddress = address };

    public async ValueTask DisposeAsync()
    {
        Anonymous.Dispose();
        await Factory.DisposeAsync();
        Certificate?.Dispose();
    }

    public static AgentHeartbeatRequest Heartbeat(string agentVersion = "1.2.3", string? capabilityRevision = null) => new()
    {
        AgentVersion = agentVersion,
        Platform = "linux",
        CapabilityRevision = capabilityRevision,
        Runtime = new AgentRuntimeInfo { OsDescription = "test-os", RuntimeVersion = "10.0.0" }
    };

    public async Task<HttpResponseMessage> SendAgentAsync(
        HttpMethod method, string path, Guid credentialId, string secret, string? protocol = "1.0", object? body = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(credentialId, secret));
        if (protocol is not null)
        {
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, protocol);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        return await (client ?? Anonymous).SendAsync(request);
    }

    public Task<HttpResponseMessage> HeartbeatAsync(EnrolledAgent agent, object? body = null, string? protocol = "1.0") =>
        SendAgentAsync(HttpMethod.Post, "/api/agent/heartbeat", agent.CredentialId, agent.Secret, protocol, body ?? Heartbeat());

    public Task<HttpResponseMessage> HeartbeatWithCredentialAsync(Guid credentialId, string secret) =>
        SendAgentAsync(HttpMethod.Post, "/api/agent/heartbeat", credentialId, secret, "1.0", Heartbeat());

    public Task<HttpResponseMessage> SyncCapabilitiesAsync(EnrolledAgent agent, object body, string? protocol = "1.0") =>
        SendAgentAsync(HttpMethod.Put, "/api/agent/capabilities", agent.CredentialId, agent.Secret, protocol, body);

    public static AgentCapabilitySyncRequest CapabilitySnapshot(params AgentCapabilityReport[] capabilities) => new()
    {
        Revision = AgentCapabilityRevision.Compute(capabilities),
        Capabilities = capabilities
    };

    public static AgentCapabilityReport CapabilityReport(
        string identifier, string support = "Supported", IReadOnlyDictionary<string, string>? metadata = null) =>
        new() { Identifier = identifier, Support = support, Metadata = metadata };

    public async Task<List<AgentCapabilityRecord>> CapabilityRowsOfAsync(Guid agentId)
    {
        await using var context = Database.CreatePlatformContext();
        var id = new AgentId(agentId);
        return await context.AgentCapabilities.AsNoTracking().Where(row => row.AgentId == id).OrderBy(row => row.Identifier).ToListAsync();
    }

    public Task<HttpResponseMessage> PollAsync(EnrolledAgent agent, string? cursor = null, string? protocol = "1.0") =>
        SendAgentAsync(HttpMethod.Get, "/api/agent/tasks" + (cursor is null ? string.Empty : $"?cursor={cursor}"), agent.CredentialId, agent.Secret, protocol);

    public async Task<AgentConnectivityRecord?> ConnectivityOfAsync(Guid agentId)
    {
        await using var context = Database.CreatePlatformContext();
        return await context.AgentConnectivity.AsNoTracking().SingleOrDefaultAsync(row => row.AgentId == new AgentId(agentId));
    }

    public async Task<JsonElement> AgentViewAsync(TenantSetup setup, Guid agentId)
    {
        using var list = await setup.Admin.GetAsync($"/api/tenants/{setup.Tenant.Id.Value}/agents?includeRevoked=true");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        return ReadJson(list).EnumerateArray().Single(entry => entry.GetProperty("agentId").GetGuid() == agentId);
    }

    public static JsonElement ReadJson(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        return document.RootElement.Clone();
    }

    private static readonly (string Password, string Hash) SharedCredential = CreateSharedCredential();

    private static (string Password, string Hash) CreateSharedCredential()
    {
        var password = $"Local-only-{Guid.NewGuid():N}!";
        return (password, new PasswordHashService().Hash(UserId.New(), password));
    }

    public async Task<Account> SeedUserAsync(bool platformAdmin = false, string? email = null, bool emailVerified = false)
    {
        var role = platformAdmin ? UserRole.PlatformAdmin : UserRole.UserAdmin;
        var user = new User(UserId.New(), "Agent test user", role);
        var identifier = $"user-{Guid.NewGuid():N}";
        await using var context = Database.CreatePlatformContext();
        context.Users.Add(user);
        var credential = new PasswordCredential(user.Id, identifier, SharedCredential.Hash, email);
        if (emailVerified) credential.MarkEmailVerified(Clock.GetUtcNow());
        context.PasswordCredentials.Add(credential);
        await context.SaveChangesAsync();
        return new Account(user.Id, identifier, SharedCredential.Password);
    }

    public async Task<Tenant> AddTenantAsync()
    {
        var tenant = new Tenant(TenantId.New(), $"Tenant {Guid.NewGuid():N}");
        await using (var context = Database.CreatePlatformContext())
        {
            context.Tenants.Add(tenant);
            await context.SaveChangesAsync();
        }
        await BackupStoreHarness.EnsureConnectionAsync(Database, tenant.Id, "local");
        return tenant;
    }

    public async Task GrantAsync(Tenant tenant, Account account)
    {
        await using var context = Database.CreatePlatformContext();
        context.TenantMemberships.Add(new TenantMembership(tenant.Id, account.UserId));
        await context.SaveChangesAsync();
    }

    public Task EntitleAsync(Tenant tenant) => ManagedService.ManagedServiceTestSupport.GrantUnlimitedAsync(Database, tenant.Id);

    public async Task<BrowserSession> SignInAsync(Account account, System.Net.CookieContainer? cookies = null)
    {
        var client = ServerAddress is null ? Factory.CreateBrowser() : CreateTrustingClient(ServerAddress, handleCookies: true, cookies);
        var session = new BrowserSession(client, Database);
        using var response = await session.SendAsync(HttpMethod.Post, "/api/auth/login",
            new { loginIdentifier = account.Identifier, password = account.Password });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return session;
    }

    public async Task<Guid> SeedStorageAreaAsync(string? root = null, bool enabled = true)
    {
        root ??= Directory.CreateTempSubdirectory("bp-area-").FullName;
        await using var context = Database.CreatePlatformContext();
        var now = Clock.GetUtcNow();
        var area = new StorageArea(Guid.NewGuid(), "Area " + Guid.NewGuid().ToString("N"), root, "device:test", null, enabled, false, null, now);
        context.StorageAreas.Add(area);
        await context.SaveChangesAsync();
        await Factory.Services.GetRequiredService<BackupPlatform.Api.Storage.StorageAreaCatalog>().RefreshAsync(CancellationToken.None);
        return area.Id;
    }

    public async Task<TenantSetup> CreateTenantAsync(bool enrollmentEnabled = true)
    {
        var tenant = await AddTenantAsync();
        var account = await SeedUserAsync();
        await GrantAsync(tenant, account);
        if (enrollmentEnabled)
        {
            await SetEnrollmentAsync(tenant, true);
        }
        else
        {
            await using var context = Database.CreatePlatformContext();
            context.TenantAgentEnrollmentPolicies.Add(new TenantAgentEnrollmentPolicy(tenant.Id, false, account.UserId, Clock.GetUtcNow()));
            await context.SaveChangesAsync();
        }
        return new TenantSetup(tenant, account, await SignInAsync(account));
    }

    public async Task SetEnrollmentAsync(Tenant tenant, bool enabled)
    {
        var platformAdmin = await SeedUserAsync(platformAdmin: true);
        var session = await SignInAsync(platformAdmin);
        using var response = await session.SendAsync(HttpMethod.Put, $"/api/platform/tenants/{tenant.Id.Value}/agent-enrollment", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task SetAgentSettingsAsync(string? serverUrl, int lifetimeMinutes)
    {
        var platformAdmin = await SeedUserAsync(platformAdmin: true);
        var session = await SignInAsync(platformAdmin);
        using var response = await session.SendAsync(HttpMethod.Put, "/api/platform/agent-settings",
            new { serverUrl, enrollmentTokenLifetimeMinutes = lifetimeMinutes });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task<(Guid TokenId, string Token)> CreateTokenAsync(TenantSetup setup)
    {
        using var response = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/agent-enrollment-tokens");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = ReadJson(response);
        return (json.GetProperty("tokenId").GetGuid(), json.GetProperty("token").GetString()!);
    }

    public static AgentEnrollmentRequest EnrollmentRequest(string token, Guid? installationId = null, string protocolVersion = "1.0") => new()
    {
        EnrollmentToken = token,
        InstallationId = installationId ?? Guid.NewGuid(),
        AgentVersion = "1.2.3",
        ProtocolVersion = protocolVersion,
        Platform = "linux",
        HostName = "integration-host",
        Capabilities = ["backup.file-system"]
    };

    public Task<HttpResponseMessage> PostEnrollAsync(AgentEnrollmentRequest request) =>
        Anonymous.PostAsJsonAsync("/api/agent/enroll", request);

    public async Task<EnrolledAgent> EnrollAsync(TenantSetup setup, Guid? installationId = null, string protocolVersion = "1.0")
    {
        var (_, token) = await CreateTokenAsync(setup);
        var request = EnrollmentRequest(token, installationId, protocolVersion);
        using var response = await PostEnrollAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = ReadJson(response);
        var credential = json.GetProperty("credential");
        return new EnrolledAgent(
            json.GetProperty("agentId").GetGuid(), credential.GetProperty("credentialId").GetGuid(),
            credential.GetProperty("secret").GetString()!, setup.Tenant.Id.Value, request.InstallationId);
    }

    public async Task<EnrolledAgent> DeclareBackupCapabilityAsync(EnrolledAgent agent)
    {
        await using var context = Database.CreatePlatformContext();
        context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
            BackupPlatform.Contracts.Backups.BackupTaskProtocol.MultiDestinationCapability, CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
            BackupPlatform.Contracts.Backups.TaskStorageProtocol.DirectCapability, CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
            BackupPlatform.Contracts.Backups.BackupTaskProtocol.UploadBandwidthLimitCapability, CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
            "file-system.backup.full", CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        foreach (var engineCapability in new[] { BackupPlatform.Domain.Backups.DatabaseEngines.MsSql + ".backup.full" })
            context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
                engineCapability, CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
            "file-system.restore.full", CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        context.AgentCapabilities.Add(new AgentCapabilityRecord(new AgentId(agent.AgentId), new TenantId(agent.TenantId),
            "file-system.restore.precheck", CapabilitySupport.Supported, null, "fixture", DateTimeOffset.UtcNow));
        await context.SaveChangesAsync();
        return agent;
    }

    public static async Task<HttpResponseMessage> AgentCallAsync(
        HttpClient client, HttpMethod method, string path, Guid credentialId, string secret)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Authorization", AgentAuthorizationScheme.FormatHeaderValue(credentialId, secret));
        return await client.SendAsync(request);
    }

    public Task<HttpResponseMessage> AgentCallAsync(HttpMethod method, string path, Guid credentialId, string secret) =>
        AgentCallAsync(Anonymous, method, path, credentialId, secret);

    public Task<HttpResponseMessage> AgentMeAsync(Guid credentialId, string secret) =>
        AgentCallAsync(HttpMethod.Get, "/api/agent/me", credentialId, secret);

    public async Task<(Guid CredentialId, string Secret, int Generation)> BeginRotationAsync(Guid credentialId, string secret)
    {
        using var response = await AgentCallAsync(HttpMethod.Post, "/api/agent/credential/rotate", credentialId, secret);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = ReadJson(response);
        return (json.GetProperty("credentialId").GetGuid(), json.GetProperty("secret").GetString()!, json.GetProperty("generation").GetInt32());
    }

    public async Task<string> DumpAgentTablesAsync()
    {
        await using var connection = await RuntimeSession.OpenPlatformAsync(Database.ConnectionString);
        var text = new System.Text.StringBuilder();
        foreach (var table in new[] { "agent_enrollment_tokens", "agent_credentials", "agents", "tenant_agent_enrollment_policies" })
        {
            await using var command = new NpgsqlCommand($"SELECT coalesce(string_agg(row_to_json(t)::text, E'\\n'), '') FROM {table} t", connection);
            text.AppendLine((string)(await command.ExecuteScalarAsync())!);
        }
        return text.ToString();
    }

    public async Task<List<BackupPlatform.Agents.Credentials.AgentCredential>> CredentialsOfAsync(Guid agentId)
    {
        await using var context = Database.CreatePlatformContext();
        var id = new AgentId(agentId);
        return await context.AgentCredentials.AsNoTracking().Where(row => row.AgentId == id).OrderBy(row => row.Generation).ThenBy(row => row.IssuedAt).ToListAsync();
    }
}

internal sealed record TenantSetup(Tenant Tenant, Account Account, BrowserSession Admin);
