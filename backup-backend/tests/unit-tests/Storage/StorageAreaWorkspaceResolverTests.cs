using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.UnitTests.Storage;

public sealed class StorageAreaWorkspaceResolverTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly StoragePutOptions FailIfExists = new(StorageOverwritePolicy.Fail);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bp-resolver-" + Guid.NewGuid().ToString("N"));

    public StorageAreaWorkspaceResolverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Area(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static StorageAreaEntry Entry(string root, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "Area", root, "device:1", null, true, false, null, Now, Now);

    private static BackupStorageOptions Options(Guid tenant, string scope) =>
        new()
        {
            Central = new BackupCentralStorageSettings
            {
                TenantScopes = new Dictionary<string, string> { [tenant.ToString()] = scope }
            }
        };

    [Fact]
    public async Task A_bound_workspace_resolves_to_its_area_with_the_existing_scope_folder()
    {
        var tenant = Guid.NewGuid();
        var area = Entry(Area("bound"));
        var catalog = new FakeCatalog();
        catalog.Add(area, tenant, available: true);
        var resolver = new StorageAreaWorkspaceResolver(catalog, Options(tenant, "tenant-a"));

        var provider = Assert.IsType<CentralStorageProvider>(resolver.Resolve(new TenantId(tenant)));

        Assert.Equal(area.RootDirectory, provider.Options.RootDirectory);
        Assert.Equal("tenant-a", provider.Options.TenantScope);
        await provider.PutAsync(new StorageObjectKey("mssql/sales.bak"), new MemoryStream([1, 2, 3]), FailIfExists, null, CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(area.RootDirectory, "tenants", "tenant-a", "mssql", "sales.bak")));
    }

    [Fact]
    public void An_unbound_workspace_resolves_to_nothing_and_not_the_old_root()
    {
        var tenant = Guid.NewGuid();
        var resolver = new StorageAreaWorkspaceResolver(new FakeCatalog(), Options(tenant, "tenant-a"));

        Assert.Null(resolver.Resolve(new TenantId(tenant)));
    }

    [Fact]
    public void A_workspace_without_a_scope_resolves_to_nothing()
    {
        var tenant = Guid.NewGuid();
        var catalog = new FakeCatalog();
        catalog.Add(Entry(Area("no-scope")), tenant, available: true);
        var resolver = new StorageAreaWorkspaceResolver(catalog, new BackupStorageOptions { Central = new BackupCentralStorageSettings { AllTenants = false } });

        Assert.Null(resolver.Resolve(new TenantId(tenant)));
    }

    [Fact]
    public void The_provider_is_reused_until_the_area_root_or_availability_changes()
    {
        var tenant = Guid.NewGuid();
        var first = Entry(Area("first"));
        var catalog = new FakeCatalog();
        catalog.Add(first, tenant, available: true);
        var resolver = new StorageAreaWorkspaceResolver(catalog, Options(tenant, "tenant-a"));
        var workspace = new TenantId(tenant);
        var original = resolver.Resolve(workspace);

        Assert.Same(original, resolver.Resolve(workspace));

        catalog.Available.Remove(first.Id);
        var unavailable = resolver.Resolve(workspace);
        Assert.NotSame(original, unavailable);

        catalog.Available.Add(first.Id);
        Assert.NotSame(unavailable, resolver.Resolve(workspace));

        var moved = Entry(Area("second"), first.Id);
        catalog.AreasById[first.Id] = moved;
        var retargeted = Assert.IsType<CentralStorageProvider>(resolver.Resolve(workspace));
        Assert.Equal(moved.RootDirectory, retargeted.Options.RootDirectory);
    }

    [Fact]
    public void Workspaces_with_different_scopes_on_one_area_get_their_own_provider()
    {
        var firstTenant = Guid.NewGuid();
        var secondTenant = Guid.NewGuid();
        var area = Entry(Area("shared"));
        var catalog = new FakeCatalog();
        catalog.Add(area, firstTenant, available: true);
        catalog.Bindings[secondTenant] = area.Id;
        var options = Options(firstTenant, "tenant-a");
        options.Central!.TenantScopes[secondTenant.ToString()] = "tenant-b";
        var resolver = new StorageAreaWorkspaceResolver(catalog, options);

        var first = Assert.IsType<CentralStorageProvider>(resolver.Resolve(new TenantId(firstTenant)));
        var second = Assert.IsType<CentralStorageProvider>(resolver.Resolve(new TenantId(secondTenant)));

        Assert.NotSame(first, second);
        Assert.Equal("tenant-a", first.Options.TenantScope);
        Assert.Equal("tenant-b", second.Options.TenantScope);
    }

    private sealed class FakeCatalog : IStorageAreaCatalog
    {
        public Dictionary<Guid, StorageAreaEntry> AreasById { get; } = [];
        public Dictionary<Guid, Guid> Bindings { get; } = [];
        public HashSet<Guid> Available { get; } = [];

        public void Add(StorageAreaEntry area, Guid tenant, bool available)
        {
            AreasById[area.Id] = area;
            Bindings[tenant] = area.Id;
            if (available) Available.Add(area.Id);
        }

        public IReadOnlyList<StorageAreaEntry> Areas => AreasById.Values.ToList();
        public Task EnsureLoadedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds => Bindings;

        public bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area)
        {
            if (Bindings.TryGetValue(workspaceId, out var areaId) && AreasById.TryGetValue(areaId, out var found))
            {
                area = found;
                return true;
            }
            area = null!;
            return false;
        }

        public bool IsAvailable(Guid areaId) => Available.Contains(areaId);

        public int WorkspaceCount(Guid areaId) => Bindings.Values.Count(id => id == areaId);
    }
}
