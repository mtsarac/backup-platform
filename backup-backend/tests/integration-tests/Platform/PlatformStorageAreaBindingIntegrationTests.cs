using System.Net;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.IntegrationTests.ManagedService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static BackupPlatform.IntegrationTests.ManagedService.ManagedServiceTestSupport;

namespace BackupPlatform.IntegrationTests;

public sealed class PlatformStorageAreaBindingIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private const string AreasPath = "/api/platform/storage/areas";
    private readonly string _root = CreateRoot();

    private static string CreateRoot()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "bp-tests", "bp-bindings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllLines(Path.Combine(root, "test-mountinfo"),
        [
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            $"33 21 8:16 / {root} rw,relatime - ext4 /dev/sdb1 rw"
        ]);
        return root;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string NewDirectory(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string UniqueName(string prefix = "Area") => $"{prefix} {Guid.NewGuid():N}";

    private async Task<(AgentWorld World, BrowserSession Admin, Account Account)> StartAsync(PostgreSqlFixture fixture)
    {
        await using (var context = fixture.CreatePlatformContext())
        {
            await context.Database.ExecuteSqlRawAsync("DELETE FROM workspace_storage_bindings");
            await context.Database.ExecuteSqlRawAsync("DELETE FROM storage_areas");
        }
        var world = await AgentWorld.CreateAsync(fixture, configuration: new Dictionary<string, string?>
        {
            ["Storage:Areas:CatalogRefreshSeconds"] = "1",
            ["Storage:Areas:MountInfoPath"] = Path.Combine(_root, "test-mountinfo")
        });
        var account = await world.SeedUserAsync(platformAdmin: true);
        return (world, await world.SignInAsync(account), account);
    }

    private async Task<Guid> CreateAreaAsync(BrowserSession admin, string name)
    {
        var reply = await CallAsync(admin, HttpMethod.Post, AreasPath, new { name, rootDirectory = NewDirectory(name) });
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        return reply.Json.GetProperty("id").GetGuid();
    }

    private async Task BindAsync(TenantId tenantId, Guid areaId)
    {
        await using var context = fixture.CreatePlatformContext();
        context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(tenantId, areaId, DateTimeOffset.UtcNow));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task A_workspace_has_one_binding_and_a_bound_area_cannot_be_deleted()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var areaId = await CreateAreaAsync(admin, UniqueName());
        var tenant = await world.CreateTenantAsync();
        await BindAsync(tenant.Tenant.Id, areaId);
        await using (var context = fixture.CreatePlatformContext())
        {
            var binding = await context.WorkspaceStorageBindings.SingleAsync(item => item.TenantId == tenant.Tenant.Id);
            Assert.Equal(areaId, binding.StorageAreaId);
            var duplicate = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO workspace_storage_bindings (\"TenantId\", \"StorageAreaId\", \"CreatedAt\", \"UpdatedAt\") VALUES ({tenant.Tenant.Id.Value}, {areaId}, now(), now())"));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        }
        await using (var context = fixture.CreatePlatformContext())
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM storage_areas WHERE \"Id\" = {areaId}"));
            Assert.Equal(PostgresErrorCodes.RestrictViolation, refused.SqlState);
        }
    }

    [Fact]
    public async Task The_catalog_reports_an_area_unavailable_when_its_root_disappears()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var root = NewDirectory("availability");
        var created = await CallAsync(admin, HttpMethod.Post, AreasPath, new { name = UniqueName(), rootDirectory = root });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var id = created.Json.GetProperty("id").GetGuid();
        var catalog = world.Factory.Services.GetRequiredService<StorageAreaCatalog>();

        await catalog.RefreshAsync(CancellationToken.None);
        Assert.True(catalog.IsAvailable(id));

        Directory.Delete(root, recursive: true);
        await catalog.RefreshAsync(CancellationToken.None);
        Assert.False(catalog.IsAvailable(id));
    }

    [Fact]
    public async Task A_direct_binding_change_appears_in_the_catalog_within_the_interval()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var first = await CreateAreaAsync(admin, UniqueName("First"));
        var second = await CreateAreaAsync(admin, UniqueName("Second"));
        var tenant = await world.CreateTenantAsync();
        var catalog = world.Factory.Services.GetRequiredService<StorageAreaCatalog>();

        await BindAsync(tenant.Tenant.Id, first);
        await catalog.RefreshAsync(CancellationToken.None);

        Assert.True(catalog.TryGetAreaForWorkspace(tenant.Tenant.Id.Value, out var bound));
        Assert.Equal(first, bound.Id);

        await using (var context = fixture.CreatePlatformContext())
        {
            Assert.Equal(1, await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE workspace_storage_bindings SET \"StorageAreaId\" = {second} WHERE \"TenantId\" = {tenant.Tenant.Id.Value}"));
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (catalog.TryGetAreaForWorkspace(tenant.Tenant.Id.Value, out var current) && current.Id == second) return;
            await Task.Delay(200);
        }
        Assert.Fail("The binding change did not appear through the catalog within the refresh interval.");
    }

    [Fact]
    public async Task Workspace_creation_is_refused_without_an_area_and_binds_the_chosen_area()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var name = UniqueName("Tenant");
        var refused = await CallAsync(admin, HttpMethod.Post, "/api/platform/tenants", new { name });
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("storage_area_unavailable", refused.Json.GetProperty("error").GetString());
        await using (var context = fixture.CreatePlatformContext())
        {
            Assert.False(await context.Tenants.AnyAsync(tenant => tenant.Name == name));
        }

        var areaId = await CreateAreaAsync(admin, UniqueName());
        var created = await CallAsync(admin, HttpMethod.Post, "/api/platform/tenants", new { name });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var tenantId = created.Json.GetProperty("tenantId").GetGuid();
        await using (var context = fixture.CreatePlatformContext())
        {
            Assert.Equal(areaId, (await context.WorkspaceStorageBindings.SingleAsync(item => item.TenantId == new TenantId(tenantId))).StorageAreaId);
        }
    }

    [Fact]
    public async Task Workspace_creation_is_refused_on_a_disabled_area()
    {
        var (world, admin, _) = await StartAsync(fixture);
        await using var _ = world;
        var areaId = await CreateAreaAsync(admin, UniqueName());
        var disabled = await CallAsync(admin, HttpMethod.Put, $"{AreasPath}/{areaId}", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, disabled.Status);


        var name = UniqueName("Tenant");
        var refused = await CallAsync(admin, HttpMethod.Post, "/api/platform/tenants", new { name });
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal("area_disabled", refused.Json.GetProperty("error").GetString());
        await using var context = fixture.CreatePlatformContext();
        Assert.False(await context.Tenants.AnyAsync(tenant => tenant.Name == name));
    }

}
