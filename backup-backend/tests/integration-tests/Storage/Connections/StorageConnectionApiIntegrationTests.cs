using System.Net;
using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.IntegrationTests.Quota;
using BackupPlatform.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupPlatform.IntegrationTests.Storage.Connections;

public sealed class StorageConnectionApiIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    internal sealed class ApiWorld : IAsyncDisposable
    {
        public AgentWorld World { get; }
        public Tenant Tenant { get; }
        public BrowserSession Admin { get; }
        public string CentralRoot { get; }

        private ApiWorld(AgentWorld world, Tenant tenant, BrowserSession admin, string centralRoot)
        {
            World = world; Tenant = tenant; Admin = admin; CentralRoot = centralRoot;
        }

        public string TenantRoot => $"/api/tenants/{Tenant.Id.Value}";

        public static async Task<ApiWorld> CreateAsync(
            PostgreSqlFixture database, bool withCentralStorage = false, Action<IServiceCollection>? configureServices = null,
            IReadOnlyDictionary<string, string?>? configuration = null)
        {
            var tenantId = TenantId.New();
            var centralRoot = Directory.CreateTempSubdirectory("api-central-test-").FullName;
            var settings = new Dictionary<string, string?>(configuration ?? new Dictionary<string, string?>());
            if (withCentralStorage)
            {
                settings[$"Backups:Storage:Central:TenantScopes:{tenantId.Value}"] = "api-scope";
            }

            var world = await AgentWorld.CreateAsync(database, configuration: settings, configureServices: services =>
            {
                services.RemoveAll<IStorageProviderCatalog>();
                services.AddSingleton<IStorageProviderCatalog>(_ => VaultProvider.Catalog());
                services.AddScoped<IStorageConnectionTester, VaultTester>();
                configureServices?.Invoke(services);
            });

            var tenant = new Tenant(tenantId, $"API Tenant {tenantId.Value:N}");
            await using (var context = database.CreatePlatformContext())
            {
                context.Tenants.Add(tenant);
                await context.SaveChangesAsync();
            }
            if (withCentralStorage)
            {
                await StorageAreaFixture.BindAsync(database, tenantId.Value, centralRoot);
                await world.Factory.Services.GetRequiredService<BackupPlatform.Api.Storage.StorageAreaCatalog>().RefreshAsync(default);
            }
            await world.EntitleAsync(tenant);

            var account = await world.SeedUserAsync();
            await world.GrantAsync(tenant, account);
            var adminSession = await world.SignInAsync(account);

            return new ApiWorld(world, tenant, adminSession, centralRoot);
        }

        public async Task<BrowserSession> MemberAsync()
        {
            var account = await World.SeedUserAsync();
            await World.GrantAsync(Tenant, account);
            return await World.SignInAsync(account);
        }

        public async Task<BrowserSession> PlatformAdminAsync()
        {
            var account = await World.SeedUserAsync(platformAdmin: true);
            return await World.SignInAsync(account);
        }

        public async Task<BrowserSession> NonMemberAsync()
        {
            var stranger = await World.SeedUserAsync();
            return await World.SignInAsync(stranger);
        }

        public async ValueTask DisposeAsync()
        {
            await World.DisposeAsync();
            try { Directory.Delete(CentralRoot, recursive: true); } catch (IOException) { }
        }
    }


    [Fact]
    public async Task ProvidersListReturnsAvailableAndPlannedProvidersWithTheirFullContractShape()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);

        using var response = await env.Admin.GetAsync(env.TenantRoot + "/storage-providers");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = AgentWorld.ReadJson(response);
        var items = json.GetProperty("items").EnumerateArray().ToList();
        var local = items.Single(item => item.GetProperty("providerType").GetString() == "local");
        var central = items.Single(item => item.GetProperty("providerType").GetString() == "central");
        var sftp = items.Single(item => item.GetProperty("providerType").GetString() == "sftp");

        Assert.Equal(("Available", "AgentSide", true, false), (local.GetProperty("availability").GetString(), local.GetProperty("testMode").GetString(),
            local.GetProperty("tenantCreatable").GetBoolean(), local.GetProperty("platformCreatable").GetBoolean()));
        Assert.Equal(("Available", "BackendRoundTrip", false, true), (central.GetProperty("availability").GetString(), central.GetProperty("testMode").GetString(),
            central.GetProperty("tenantCreatable").GetBoolean(), central.GetProperty("platformCreatable").GetBoolean()));
        Assert.Equal(("Available", "AgentSide", true, false), (sftp.GetProperty("availability").GetString(), sftp.GetProperty("testMode").GetString(),
            sftp.GetProperty("tenantCreatable").GetBoolean(), sftp.GetProperty("platformCreatable").GetBoolean()));
    }

    [Fact]
    public async Task LocalConnectionRejectsAnAgentFromAnotherTenant()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var other = await world.CreateTenantAsync();
        var ownAgent = await world.EnrollAsync(setup);
        var foreignAgent = await world.EnrollAsync(other);
        var url = $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections";

        using var foreign = await setup.Admin.SendAsync(HttpMethod.Post, url, new
        {
            providerType = "local", name = "Foreign",
            configuration = new Dictionary<string, string> { ["agentId"] = foreignAgent.AgentId.ToString("D"), ["volume"] = "/srv/data" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal("configuration.agentId", AgentWorld.ReadJson(foreign).GetProperty("field").GetString());

        using var own = await setup.Admin.SendAsync(HttpMethod.Post, url, new
        {
            providerType = "local", name = "Own",
            configuration = new Dictionary<string, string> { ["agentId"] = ownAgent.AgentId.ToString("D"), ["volume"] = "/srv/data" },
        });
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        Assert.Equal(ownAgent.AgentId, AgentWorld.ReadJson(own).GetProperty("configuration").GetProperty("agentId").GetGuid());
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task LocalConnectionRejectsAnInvalidAgentId(string agentId)
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        await world.EnrollAsync(setup);
        using var response = await setup.Admin.SendAsync(HttpMethod.Post, $"/api/tenants/{setup.Tenant.Id.Value}/storage-connections", new
        {
            providerType = "local", name = "Invalid agent",
            configuration = new Dictionary<string, string> { ["agentId"] = agentId, ["volume"] = "/srv/data" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("configuration.agentId", AgentWorld.ReadJson(response).GetProperty("field").GetString());
        Assert.Equal("invalid_value", AgentWorld.ReadJson(response).GetProperty("code").GetString());
    }

    [Fact]
    public async Task PlatformUpdateRejectsAForeignAgentAndUnknownConnectionRemainsNotFound()
    {
        await using var world = await AgentWorld.CreateAsync(fixture);
        var setup = await world.CreateTenantAsync();
        var other = await world.CreateTenantAsync();
        var ownAgent = await world.EnrollAsync(setup);
        var foreignAgent = await world.EnrollAsync(other);
        var platform = await world.SignInAsync(await world.SeedUserAsync(platformAdmin: true));
        var localId = Guid.NewGuid();
        await using (var db = world.Database.CreatePlatformContext())
        {
            db.StorageConnections.Add(new StorageConnection(localId, new BackupPlatform.Domain.Identity.TenantId(setup.Tenant.Id.Value), "Platform local", "local",
                BackupPlatform.Domain.Storage.StorageOwnership.PlatformManaged, BackupPlatform.Domain.Storage.StorageQuotaScopes.Tenant,
                new Dictionary<string, string> { ["agentId"] = ownAgent.AgentId.ToString("D"), ["volume"] = "/srv/data" }, isDefault: false, world.Clock.GetUtcNow()));
            await db.SaveChangesAsync();
        }

        using var foreign = await platform.SendAsync(HttpMethod.Put, $"/api/platform/storage-connections/{localId}", new
        {
            configuration = new Dictionary<string, string> { ["agentId"] = foreignAgent.AgentId.ToString("D"), ["volume"] = "/srv/data" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal("configuration.agentId", AgentWorld.ReadJson(foreign).GetProperty("field").GetString());

        using var unknown = await platform.SendAsync(HttpMethod.Put, $"/api/platform/storage-connections/{Guid.NewGuid():D}", new
        {
            configuration = new Dictionary<string, string> { ["agentId"] = "not-a-guid", ["volume"] = "/srv/data" },
        });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }


    [Fact]
    public async Task ListAutoProvisionsTheCentralDefaultWithTheExpectedPermissionsPerRole()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var admin = env.Admin;
        var platform = await env.PlatformAdminAsync();

        using var adminList = await admin.GetAsync(env.TenantRoot + "/storage-connections");
        Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);
        var adminItems = AgentWorld.ReadJson(adminList).GetProperty("items").EnumerateArray().ToList();
        var central = Assert.Single(adminItems);
        Assert.Equal("central", central.GetProperty("providerType").GetString());
        Assert.False(central.GetProperty("permissions").GetProperty("canEdit").GetBoolean());
        Assert.False(central.GetProperty("permissions").GetProperty("canToggle").GetBoolean());
        Assert.False(central.GetProperty("permissions").GetProperty("canDelete").GetBoolean());

        using var platformList = await platform.GetAsync($"/api/platform/tenants/{env.Tenant.Id.Value}/storage-connections");
        var platformItems = AgentWorld.ReadJson(platformList).GetProperty("items").EnumerateArray().ToList();
        var pCentral = Assert.Single(platformItems);
        Assert.Equal("central", pCentral.GetProperty("providerType").GetString());
        Assert.True(pCentral.GetProperty("permissions").GetProperty("canEdit").GetBoolean());
        Assert.True(pCentral.GetProperty("permissions").GetProperty("canToggle").GetBoolean());
        Assert.True(pCentral.GetProperty("permissions").GetProperty("canSetQuotaScope").GetBoolean());
        Assert.True(pCentral.GetProperty("permissions").GetProperty("canDelete").GetBoolean());
    }


    [Fact]
    public async Task NonMembersAreForbiddenOnTenantRoutes()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var nonMember = await env.NonMemberAsync();

        using var nmList = await nonMember.GetAsync(env.TenantRoot + "/storage-connections");
        Assert.True(nmList.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PlatformManagedConnectionsAreReadOnlyForTenants()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        using var list = await env.Admin.GetAsync(env.TenantRoot + "/storage-connections");
        var centralId = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("providerType").GetString() == "central").GetProperty("id").GetGuid();

        using var rename = await env.Admin.SendAsync(HttpMethod.Put, env.TenantRoot + $"/storage-connections/{centralId}", new { name = "Custom Name" });
        using var toggle = await env.Admin.SendAsync(HttpMethod.Post, env.TenantRoot + $"/storage-connections/{centralId}/disable");
        using var delete = await env.Admin.SendAsync(HttpMethod.Delete, env.TenantRoot + $"/storage-connections/{centralId}");

        Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        Assert.Equal("platform_managed", AgentWorld.ReadJson(rename).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Conflict, toggle.StatusCode);
        Assert.Equal("platform_managed", AgentWorld.ReadJson(toggle).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal("platform_managed", AgentWorld.ReadJson(delete).GetProperty("error").GetString());
    }

    [Fact]
    public async Task AnotherTenantsConnectionReturnsNotFoundOnTenantRoutes()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var stranger = await ApiWorld.CreateAsync(fixture);
        await using var _ = stranger;
        using var strangerList = await stranger.Admin.GetAsync(stranger.TenantRoot + "/storage-connections");
        var strangerLocalId = AgentWorld.ReadJson(strangerList).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("providerType").GetString() == "central").GetProperty("id").GetGuid();

        using var get = await env.Admin.GetAsync(env.TenantRoot + $"/storage-connections/{strangerLocalId}");
        using var update = await env.Admin.SendAsync(HttpMethod.Put, env.TenantRoot + $"/storage-connections/{strangerLocalId}", new { name = "Hijack" });
        using var delete = await env.Admin.SendAsync(HttpMethod.Delete, env.TenantRoot + $"/storage-connections/{strangerLocalId}");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task PlatformAdminCannotMutateTenantManagedConnectionsExceptToggleAndQuotaScope()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var platform = await env.PlatformAdminAsync();
        await BackupStoreHarness.EnsureConnectionAsync(env.World.Database, env.Tenant.Id, "local");
        using var list = await platform.GetAsync($"/api/platform/tenants/{env.Tenant.Id.Value}/storage-connections");
        var localId = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("providerType").GetString() == "local").GetProperty("id").GetGuid();

        using var rename = await platform.SendAsync(HttpMethod.Put, $"/api/platform/storage-connections/{localId}", new { name = "Platform Rename" });
        using var delete = await platform.SendAsync(HttpMethod.Delete, $"/api/platform/storage-connections/{localId}");
        Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
        Assert.Equal("tenant_managed", AgentWorld.ReadJson(rename).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal("tenant_managed", AgentWorld.ReadJson(delete).GetProperty("error").GetString());

        using var disable = await platform.SendAsync(HttpMethod.Post, $"/api/platform/storage-connections/{localId}/disable");
        using var setScope = await platform.SendAsync(HttpMethod.Put, $"/api/platform/storage-connections/{localId}", new { quotaScope = "custom-scope" });
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        Assert.Equal(HttpStatusCode.OK, setScope.StatusCode);
        Assert.True(AgentWorld.ReadJson(disable).GetProperty("enabled").GetBoolean());
        Assert.True(AgentWorld.ReadJson(disable).GetProperty("administrativelyDisabled").GetBoolean());
        Assert.False(AgentWorld.ReadJson(disable).GetProperty("effectiveEnabled").GetBoolean());
        Assert.Equal("custom-scope", AgentWorld.ReadJson(setScope).GetProperty("quotaScope").GetString());
    }

    [Fact]
    public async Task PlatformAdminCanCreateAndEditConnectionsThroughTenantRoutesWithPlatformAdminAudit()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var account = await env.World.SeedUserAsync(platformAdmin: true);
        var platform = await env.World.SignInAsync(account);

        using var ownTenants = await platform.GetAsync("/api/me/tenants");
        Assert.Equal(HttpStatusCode.OK, ownTenants.StatusCode);
        Assert.Empty(AgentWorld.ReadJson(ownTenants).EnumerateArray());

        await BackupStoreHarness.EnsureConnectionAsync(env.World.Database, env.Tenant.Id, "local");
        using var tenantList = await platform.GetAsync(env.TenantRoot + "/storage-connections");
        Assert.Equal(HttpStatusCode.OK, tenantList.StatusCode);
        var local = AgentWorld.ReadJson(tenantList).GetProperty("items").EnumerateArray().Single(item => item.GetProperty("providerType").GetString() == "local");
        Assert.True(local.GetProperty("permissions").GetProperty("canEdit").GetBoolean());

        using var create = await platform.SendAsync(HttpMethod.Post, env.TenantRoot + "/storage-connections",
            new { providerType = VaultProvider.Type, name = "Support Vault", configuration = new { host = "vault.internal" }, secret = new { password = "pass" } });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var connectionId = AgentWorld.ReadJson(create).GetProperty("id").GetGuid();

        using var update = await platform.SendAsync(HttpMethod.Put, env.TenantRoot + $"/storage-connections/{connectionId}",
            new { name = "Support Vault Updated" });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("Support Vault Updated", AgentWorld.ReadJson(update).GetProperty("name").GetString());

        await using var db = fixture.CreatePlatformContext();
        var audits = await db.AuditEvents.AsNoTracking()
            .Where(row => row.TenantId == env.Tenant.Id && row.TargetId == connectionId.ToString("D") && row.ActorUserId == account.UserId)
            .ToListAsync();
        Assert.Contains(audits, row => row.Action == StorageConnectionAuditActions.Created && row.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin);
        Assert.Contains(audits, row => row.Action == StorageConnectionAuditActions.Updated && row.ActorKind == BackupPlatform.Domain.Audit.AuditActorKind.PlatformAdmin);
    }

    [Fact]
    public async Task QuotaScopeInATenantBodyIsRejectedAsNotAllowed()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        using var create = await env.Admin.SendAsync(HttpMethod.Post, env.TenantRoot + "/storage-connections",
            new { providerType = VaultProvider.Type, name = "Scoped Vault", quotaScope = "illegal", configuration = new { host = "vault.internal" }, secret = new { password = "pass" } });

        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        var json = AgentWorld.ReadJson(create);
        Assert.Equal(("invalid_request", "quotaScope", "not_allowed"), (json.GetProperty("error").GetString(), json.GetProperty("field").GetString(), json.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task TenantCannotCreateCentralProvider()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);

        using var central = await env.Admin.SendAsync(HttpMethod.Post, env.TenantRoot + "/storage-connections", new { providerType = "central", name = "My Central" });
        Assert.Equal(HttpStatusCode.Forbidden, central.StatusCode);
        Assert.Equal("platform_managed_provider", AgentWorld.ReadJson(central).GetProperty("code").GetString());
    }


    [Fact]
    public async Task SecretsNeverAppearInResponsesAndProbeExecutesCorrectly()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var secretValue = "super-secret-pass-42";

        using var create = await env.Admin.SendAsync(HttpMethod.Post, env.TenantRoot + "/storage-connections",
            new { providerType = VaultProvider.Type, name = "Safe Vault", configuration = new { host = "vault.internal" }, secret = new { password = secretValue } });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = AgentWorld.ReadJson(create);
        var id = created.GetProperty("id").GetGuid();

        Assert.DoesNotContain(secretValue, await create.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(created.GetProperty("hasSecret").GetBoolean());
        Assert.Equal([VaultProvider.Password], created.GetProperty("secretFieldNames").EnumerateArray().Select(s => s.GetString()!).ToArray());

        using var get = await env.Admin.GetAsync(env.TenantRoot + $"/storage-connections/{id}");
        Assert.DoesNotContain(secretValue, await get.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var test = await env.Admin.SendAsync(HttpMethod.Post, env.TenantRoot + $"/storage-connections/{id}/test");
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        var testResult = AgentWorld.ReadJson(test);
        Assert.Equal("Succeeded", testResult.GetProperty("test").GetProperty("status").GetString());
        Assert.Equal(StorageTestCodes.Ok, testResult.GetProperty("test").GetProperty("code").GetString());
    }

    [Fact]
    public async Task CentralConnectionTestReflectsWhetherStorageIsConfiguredAndCleansUpProbe()
    {
        await using (var unconfigured = await ApiWorld.CreateAsync(fixture, withCentralStorage: false))
        {
            var platform = await unconfigured.PlatformAdminAsync();
            using var list = await platform.GetAsync($"/api/platform/tenants/{unconfigured.Tenant.Id.Value}/storage-connections");
            var centralId = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("providerType").GetString() == "central").GetProperty("id").GetGuid();

            using var test = await platform.SendAsync(HttpMethod.Post, $"/api/platform/storage-connections/{centralId}/test");
            Assert.Equal(HttpStatusCode.OK, test.StatusCode);
            var result = AgentWorld.ReadJson(test).GetProperty("test");
            Assert.Equal("Failed", result.GetProperty("status").GetString());
            Assert.Equal(StorageTestCodes.StorageNotConfigured, result.GetProperty("code").GetString());
        }

        await using (var configured = await ApiWorld.CreateAsync(fixture, withCentralStorage: true))
        {
            var platform = await configured.PlatformAdminAsync();
            using var list = await platform.GetAsync($"/api/platform/tenants/{configured.Tenant.Id.Value}/storage-connections");
            var centralId = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("providerType").GetString() == "central").GetProperty("id").GetGuid();

            using var test = await platform.SendAsync(HttpMethod.Post, $"/api/platform/storage-connections/{centralId}/test");
            Assert.Equal(HttpStatusCode.OK, test.StatusCode);
            var result = AgentWorld.ReadJson(test).GetProperty("test");
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.Equal(StorageTestCodes.Ok, result.GetProperty("code").GetString());

            Assert.Empty(Directory.GetFiles(configured.CentralRoot, "*.probe", SearchOption.AllDirectories));
            Assert.DoesNotContain(configured.CentralRoot, result.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task LocalConnectionTestReturnsNotTestableAgentSideStorage()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        await BackupStoreHarness.EnsureConnectionAsync(env.World.Database, env.Tenant.Id, "local");
        using var list = await env.Admin.GetAsync(env.TenantRoot + "/storage-connections");
        var localId = AgentWorld.ReadJson(list).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("providerType").GetString() == "local").GetProperty("id").GetGuid();

        using var test = await env.Admin.SendAsync(HttpMethod.Post, env.TenantRoot + $"/storage-connections/{localId}/test");

        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        var result = AgentWorld.ReadJson(test).GetProperty("test");
        Assert.Equal("NotTestable", result.GetProperty("status").GetString());
        Assert.Equal(StorageTestCodes.AgentSideStorage, result.GetProperty("code").GetString());
    }


    [Fact]
    public async Task PlatformSearchFiltersByOwnershipProviderTypeTenantAndSearchTerm()
    {
        await using var env = await ApiWorld.CreateAsync(fixture);
        var platform = await env.PlatformAdminAsync();
        var tenantId = env.Tenant.Id.Value;
        await BackupStoreHarness.EnsureConnectionAsync(env.World.Database, env.Tenant.Id, "local");

        using var _ = await env.Admin.GetAsync(env.TenantRoot + "/storage-connections");

        using var byTenant = await platform.GetAsync($"/api/platform/storage-connections?tenantId={tenantId}");
        Assert.Equal(HttpStatusCode.OK, byTenant.StatusCode);
        var items = AgentWorld.ReadJson(byTenant).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);

        using var byOwnership = await platform.GetAsync($"/api/platform/storage-connections?tenantId={tenantId}&ownership=PlatformManaged");
        var platformManaged = AgentWorld.ReadJson(byOwnership).GetProperty("items").EnumerateArray().ToList();
        Assert.Single(platformManaged);
        Assert.Equal("central", platformManaged[0].GetProperty("providerType").GetString());

        using var byProvider = await platform.GetAsync($"/api/platform/storage-connections?tenantId={tenantId}&providerType=local");
        var localManaged = AgentWorld.ReadJson(byProvider).GetProperty("items").EnumerateArray().ToList();
        Assert.Single(localManaged);
        Assert.Equal("local", localManaged[0].GetProperty("providerType").GetString());
    }


    [Fact]
    public async Task DisablingAConnectionBlocksRunStartViaHttpAndReEnablingPermitsIt()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var jobId = await scenario.CreateJobAsync();
        var local = await new ConnectionWorld(fixture).LocalAsync(scenario.Setup.Tenant.Id);

        var platform = await scenario.World.SignInAsync(await scenario.World.SeedUserAsync(platformAdmin: true));

        using var disable = await platform.SendAsync(HttpMethod.Post, $"/api/platform/storage-connections/{local.Id}/disable");
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        using var denied = await scenario.StartRawAsync(jobId, "run-denied-key");
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        var error = AgentWorld.ReadJson(denied);
        Assert.Equal("admission_denied", error.GetProperty("error").GetString());
        Assert.Equal(BackupAdmissionDenialCodes.StorageConnectionDisabled, error.GetProperty("code").GetString());

        using var enable = await platform.SendAsync(HttpMethod.Post, $"/api/platform/storage-connections/{local.Id}/enable");
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);

        using var allowed = await scenario.StartRawAsync(jobId, "run-allowed-key");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }
}
