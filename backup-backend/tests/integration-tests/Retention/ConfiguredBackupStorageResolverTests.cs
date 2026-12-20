using BackupPlatform.Api.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.IntegrationTests;

public sealed class ConfiguredBackupStorageResolverTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "backup-resolver"));
    private static readonly TenantId TenantA = new(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly TenantId TenantB = new(Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private static readonly TenantId Unconfigured = new(Guid.Parse("33333333-3333-3333-3333-333333333333"));

    private static ConfiguredBackupStorageResolver Resolver(bool local = true, bool central = true)
    {
        var options = new BackupStorageOptions
        {
            Local = local ? new BackupLocalStorageSettings { RootDirectory = Path.Combine(Root, "local") } : null,
            Central = central
                ? new BackupCentralStorageSettings
                {
                    RootDirectory = Path.Combine(Root, "central"),
                    TenantScopes = new Dictionary<string, string> { [TenantA.Value.ToString()] = "tenant-a", [TenantB.Value.ToString("N")] = "tenant-b" }
                }
                : null
        };
        var catalog = new TestAreaCatalog();
        if (central)
        {
            catalog.Add(Path.Combine(Root, "central-a"), TenantA.Value);
            catalog.Add(Path.Combine(Root, "central-b"), TenantB.Value);
        }
        return TestStorageResolverFactory.Build(options, catalog);
    }

    [Fact]
    public void ConfiguredLocalStorageResolvesForEveryTenantUnderItsOwnNameOrDefault()
    {
        var resolver = Resolver();

        var byName = resolver.Resolve(TenantA, "local", "local");
        var byDefault = resolver.Resolve(Unconfigured, "local", "default");

        Assert.NotNull(byName);
        Assert.Same(byName, byDefault);
    }

    [Fact]
    public void CentralStorageResolvesOnlyForTenantsWithAConfiguredScopeAndNeverSharesAProviderBetweenTenants()
    {
        var resolver = Resolver();

        var a = Assert.IsType<BackupPlatform.StorageProviders.Central.CentralStorageProvider>(resolver.Resolve(TenantA, "central", "central"));
        var b = Assert.IsType<BackupPlatform.StorageProviders.Central.CentralStorageProvider>(resolver.Resolve(TenantB, "central", "default"));

        Assert.Equal(Path.Combine(Root, "central-a"), a.Options.RootDirectory);
        Assert.Equal("tenant-a", a.Options.TenantScope);
        Assert.Equal(Path.Combine(Root, "central-b"), b.Options.RootDirectory);
        Assert.NotSame(a, b);
        Assert.Null(resolver.Resolve(Unconfigured, "central", "central"));
    }

    [Theory]
    [InlineData("s3", "s3")]
    [InlineData("local", "../../etc")]
    [InlineData("local", "/var/backups")]
    [InlineData("local", "central")]
    [InlineData("local", "Local")]
    [InlineData("local", "")]
    [InlineData("LOCAL", "local")]
    [InlineData("", "")]
    [InlineData("central", "local")]
    public void AnythingElseThePersistedRowSaysResolvesToNothing(string provider, string target)
    {
        var resolver = Resolver();

        Assert.Null(resolver.Resolve(TenantA, provider, target));
    }

    [Fact]
    public void AStorageTheOperatorDidNotConfigureNeverResolves()
    {
        var noLocal = Resolver(local: false);
        var noCentral = Resolver(central: false);
        var nothing = TestStorageResolverFactory.Build(new BackupStorageOptions());

        Assert.Null(noLocal.Resolve(TenantA, "local", "default"));
        Assert.NotNull(noLocal.Resolve(TenantA, "central", "central"));
        Assert.Null(noCentral.Resolve(TenantA, "central", "central"));
        Assert.NotNull(noCentral.Resolve(TenantA, "local", "local"));
        Assert.Null(nothing.Resolve(TenantA, "local", "local"));
        Assert.Empty(nothing.ManagedStorages);
    }

    [Fact]
    public void ManagedStoragesListExactlyTheConfiguredStoragesWithTheirTenantScope()
    {
        var resolver = Resolver();

        var storages = resolver.ManagedStorages;

        Assert.Equal(3, storages.Count);
        var local = Assert.Single(storages, storage => storage.ProviderId.Value == "local");
        Assert.Null(local.TenantScope);
        Assert.Same(local.Provider, resolver.Resolve(TenantA, "local", "local"));
        var central = storages.Where(storage => storage.ProviderId.Value == "central").ToList();
        Assert.Equal(new[] { TenantA, TenantB }.Select(tenant => tenant.Value).Order(), central.Select(storage => storage.TenantScope!.Value).Order());
        foreach (var storage in central) Assert.Same(storage.Provider, resolver.Resolve(storage.TenantScope!, "central", "central"));
        Assert.Equal(storages.Count, storages.Select(storage => storage.Name).Distinct().Count());
        Assert.DoesNotContain(storages, storage => storage.Name.Contains(Root, StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidOptionsFailBeforeAnyProviderIsBuilt()
    {
        var invalid = new BackupStorageOptions { Local = new BackupLocalStorageSettings { RootDirectory = "relative" } };

        Assert.Throws<InvalidOperationException>(() => TestStorageResolverFactory.Build(invalid));
    }

    [Fact]
    public void WithAllTenantsEveryBoundWorkspaceGetsItsOwnCentralScope()
    {
        var root = Path.Combine(Root, "all-" + Guid.NewGuid().ToString("N"));
        var options = new BackupStorageOptions
        {
            Central = new BackupCentralStorageSettings
            {
                RootDirectory = root, AllTenants = true,
                TenantScopes = new Dictionary<string, string> { [TenantA.Value.ToString()] = "tenant-a" }
            }
        };
        var catalog = new TestAreaCatalog();
        catalog.Add(root, TenantA.Value);
        catalog.Add(root, Unconfigured.Value);
        var resolver = TestStorageResolverFactory.Build(options, catalog);

        var derived = resolver.Resolve(Unconfigured, "central", "central");

        Assert.NotNull(derived);
        Assert.Same(derived, resolver.Resolve(Unconfigured, "central", "default"));
        Assert.NotSame(derived, resolver.Resolve(TenantA, "central", "central"));
        Assert.Equal(Unconfigured.Value.ToString("N"), Assert.IsType<BackupPlatform.StorageProviders.Central.CentralStorageProvider>(derived).Options.TenantScope);
        var swept = resolver.ManagedStorages;
        Assert.Equal(new[] { TenantA.Value, Unconfigured.Value }.Order(), swept.Select(storage => storage.TenantScope!.Value).Order());
        Assert.Same(derived, Assert.Single(swept, storage => storage.TenantScope == Unconfigured).Provider);
    }

    [Fact]
    public void BackgroundEnumerationFollowsTheCatalogAndNotTheOldRoot()
    {
        var root = Path.Combine(Root, "background-" + Guid.NewGuid().ToString("N"));
        var old = Path.Combine(Root, "old-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(old, "tenants", TenantB.Value.ToString("N")));
        var options = new BackupStorageOptions
        {
            Central = new BackupCentralStorageSettings { RootDirectory = old, AllTenants = true }
        };
        var catalog = new TestAreaCatalog();
        var area = catalog.Add(root, TenantA.Value);
        try
        {
            var storage = Assert.Single(TestStorageResolverFactory.Build(options, catalog).ManagedStorages,
                item => item.ProviderId.Value == "central");
            Assert.Equal(TenantA, storage.TenantScope);
            Assert.Equal(area.RootDirectory, Assert.IsType<BackupPlatform.StorageProviders.Central.CentralStorageProvider>(storage.Provider).Options.RootDirectory);
        }
        finally
        {
            Directory.Delete(old, recursive: true);
        }
    }
}
