using System.Net;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Identity;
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
        var root = Path.Combine(Path.GetTempPath(), "bp-bindings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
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

    private static async Task<(AgentWorld World, BrowserSession Admin, Account Account)> StartAsync(PostgreSqlFixture fixture)
    {
        var world = await AgentWorld.CreateAsync(fixture, configuration: new Dictionary<string, string?>
        {
            ["Storage:Areas:CatalogRefreshSeconds"] = "1"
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

    private static StorageAreaAssignmentService AssignmentOf(AgentWorld world, out IServiceScope scope)
    {
        scope = world.Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<StorageAreaAssignmentService>();
    }

    [Fact]
    public async Task A_workspace_has_one_binding_and_a_bound_area_cannot_be_deleted()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var areaId = await CreateAreaAsync(admin, UniqueName());
        var tenant = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;

        var result = await assignment.AssignAsync(areaId, tenant.Tenant.Id, account.UserId, CancellationToken.None);
        Assert.Equal(StorageAreaAssignmentOutcome.Assigned, result.Outcome);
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
    public async Task An_assignment_refreshes_the_catalog_and_a_direct_binding_change_appears_within_the_interval()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var first = await CreateAreaAsync(admin, UniqueName("First"));
        var second = await CreateAreaAsync(admin, UniqueName("Second"));
        var tenant = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;
        var catalog = world.Factory.Services.GetRequiredService<StorageAreaCatalog>();

        await assignment.AssignAsync(first, tenant.Tenant.Id, account.UserId, CancellationToken.None);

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
    public async Task Assign_unbound_binds_only_workspaces_without_a_binding()
    {
        var (world, admin, account) = await StartAsync(fixture);
        await using var _ = world;
        var first = await CreateAreaAsync(admin, UniqueName("First"));
        var second = await CreateAreaAsync(admin, UniqueName("Second"));
        var bound = await world.CreateTenantAsync();
        var unbound = await world.CreateTenantAsync();
        var assignment = AssignmentOf(world, out var scope);
        using var __ = scope;

        await assignment.AssignAsync(first, bound.Tenant.Id, account.UserId, CancellationToken.None);
        await assignment.AssignUnboundAsync(second, account.UserId, CancellationToken.None);

        await using var context = fixture.CreatePlatformContext();
        Assert.Equal(first, (await context.WorkspaceStorageBindings.SingleAsync(item => item.TenantId == bound.Tenant.Id)).StorageAreaId);
        Assert.Equal(second, (await context.WorkspaceStorageBindings.SingleAsync(item => item.TenantId == unbound.Tenant.Id)).StorageAreaId);
    }
}
