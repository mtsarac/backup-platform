using BackupPlatform.Api.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupStorageOptionsTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "backup-storage-options"));
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static BackupStorageOptions Central(params (string Tenant, string Scope)[] scopes) => new()
    {
        Central = new BackupCentralStorageSettings { TenantScopes = scopes.ToDictionary(entry => entry.Tenant, entry => entry.Scope) }
    };

    [Fact]
    public void NothingConfiguredIsValidAndMeansTheBackendReachesNoStorage()
    {
        Assert.Empty(new BackupStorageOptions().Validate());
        Assert.Empty(new BackupStorageOptions { Local = new BackupLocalStorageSettings(), Central = new BackupCentralStorageSettings() }.Validate());
    }

    [Fact]
    public void AValidLocalRootAndValidScopesAreAccepted()
    {
        var options = Central((TenantA.ToString(), "tenant-a"), (TenantB.ToString("N"), "tenant-b"));
        options.Local = new BackupLocalStorageSettings { RootDirectory = Root };

        Assert.Empty(options.Validate());
        options.ThrowIfInvalid();
    }

    [Theory]
    [InlineData("relative/dir")]
    [InlineData("./here")]
    [InlineData("")]
    public void ARelativeLocalRootIsRejected(string root)
    {
        var options = new BackupStorageOptions { Local = new BackupLocalStorageSettings { RootDirectory = root } };

        var problem = Assert.Single(options.Validate());
        Assert.Contains("Backups:Storage:Local:RootDirectory", problem);
        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void ATenantKeyThatIsNotATenantIdIsRejected(string tenant)
    {
        var problem = Assert.Single(Central((tenant, "tenant-a")).Validate());

        Assert.Contains("Backups:Storage:Central:TenantScopes", problem);
    }

    [Theory]
    [InlineData("Upper")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("")]
    public void AScopeThatIsNotOneLowercaseSegmentIsRejected(string scope)
    {
        var problem = Assert.Single(Central((TenantA.ToString(), scope)).Validate());

        Assert.Contains("Backups:Storage:Central:TenantScopes", problem);
    }

    [Fact]
    public void TwoTenantsOnOneScopeAreRejectedBecauseTheyWouldShareADirectory()
    {
        var problem = Assert.Single(Central((TenantA.ToString(), "shared"), (TenantB.ToString(), "shared")).Validate());

        Assert.Contains("same scope", problem);
    }

    [Fact]
    public void OneTenantWrittenTwoWaysIsRejected()
    {
        var problem = Assert.Single(Central((TenantA.ToString("D"), "tenant-a"), (TenantA.ToString("N"), "tenant-a-again")).Validate());

        Assert.Contains("same tenant", problem);
    }

    [Fact]
    public void ProblemMessagesNeverEchoConfiguredValues()
    {
        const string secret = "TopSecretMarker";
        var options = Central((secret, secret));
        options.Local = new BackupLocalStorageSettings { RootDirectory = "relative/" + secret };

        var all = string.Join(' ', options.Validate()) + Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid).Message;

        Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResolverRefusesCentralWritesToAPlainDirectoryOnlyWhenTheAreaRequiresTheMount()
    {
        var dir = Directory.CreateTempSubdirectory("bp_test_resolver_mount_").FullName;
        try
        {
            var plainCatalog = new TestAreaCatalog();
            plainCatalog.Add(dir, TenantA);
            var plain = TestStorageResolverFactory.Build(Central((TenantA.ToString(), "tenant-a")), plainCatalog).ManagedStorages.Single().Provider;
            await plain.PutAsync(new StorageObjectKey("ok.bak"), new MemoryStream([1]), new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
            Assert.True(File.Exists(Path.Combine(dir, "tenants", "tenant-a", "ok.bak")));

            var mountCatalog = new TestAreaCatalog();
            mountCatalog.Add(dir, TenantB, mountCheckRequired: true, mountSource: "/dev/not-mounted");
            var guarded = TestStorageResolverFactory.Build(Central((TenantB.ToString(), "tenant-b")), mountCatalog).ManagedStorages.Single().Provider;
            var failure = await Assert.ThrowsAsync<StorageException>(() =>
                guarded.PutAsync(new StorageObjectKey("no.bak"), new MemoryStream([1]), new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None));

            Assert.Equal(StorageFailureKind.InvalidConfiguration, failure.Kind);
            Assert.False(Directory.Exists(Path.Combine(dir, "tenants", "tenant-b")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AllTenantsForbidsGivingATenantAnotherTenantsDerivedScope()
    {
        var stolen = Central((TenantA.ToString(), TenantB.ToString("N")));
        stolen.Central!.AllTenants = true;
        Assert.Single(stolen.Validate());

        var own = Central((TenantA.ToString(), TenantA.ToString("N")));
        own.Central!.AllTenants = true;
        Assert.Empty(own.Validate());
        Assert.Equal(TenantA.ToString("N"), own.Central.ScopeFor(TenantA));
        Assert.Equal(TenantB.ToString("N"), own.Central.ScopeFor(TenantB));
        Assert.Equal(TenantB.ToString("N"), Central().Central!.ScopeFor(TenantB));

        var none = Central();
        none.Central!.AllTenants = false;
        Assert.Null(none.Central.ScopeFor(TenantB));
    }
}
