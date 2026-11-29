using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.UnitTests.Storage;

/// <summary>
/// The guard reads mountinfo files, so every case is a synthetic file: no mount is created and nothing outside the test directory is touched.
/// The real mount behaviour is proved separately in an isolated mount namespace (issue 416).
/// </summary>
public sealed class CentralMountGuardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bp_test_mountguard_" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _self;
    private readonly string _host;
    private const string HostPoint = "/srv/backup-central";

    public CentralMountGuardTests()
    {
        _root = Path.Combine(_dir, "central");
        _self = Path.Combine(_dir, "self-mountinfo");
        _host = Path.Combine(_dir, "host-mountinfo");
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string SelfLine(string device = "0:50", string fs = "fuse.sshfs", string source = "bp@nas:/srv") => $"100 90 {device} / {_root} rw,relatime shared:1 - {fs} {source} rw\n";

    private static string HostLine(string device = "0:50", string fs = "fuse.sshfs", string source = "bp@nas:/srv", string point = HostPoint) => $"200 1 {device} / {point} rw,relatime - {fs} {source} rw\n";

    private CentralMountGuard HostGuard() => new(_root, _host, HostPoint, _self);

    private IStorageProvider Provider(CentralMountGuard guard) => new CentralStorageProvider(new CentralStorageOptions(_root, "tenant-a", guard));

    private static Task Put(IStorageProvider provider, string name = "a.bak") =>
        provider.PutAsync(new StorageObjectKey(name), new MemoryStream([1, 2, 3]), new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);

    private static void AssertRefused(StorageException exception) => Assert.Equal(StorageFailureKind.InvalidConfiguration, exception.Kind);

    [Fact]
    public async Task ARootThatIsNotAMountPointRefusesEveryWriteAndCreatesNothing()
    {
        File.WriteAllText(_self, "1 0 8:1 / / rw - ext4 /dev/sda1 rw\n");
        var provider = Provider(new CentralMountGuard(_root, selfMountInfoPath: _self));

        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(provider)));

        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task AMountedRootAcceptsWrites()
    {
        File.WriteAllText(_self, SelfLine());
        var provider = Provider(new CentralMountGuard(_root, selfMountInfoPath: _self));

        await Put(provider);

        Assert.True(File.Exists(Path.Combine(_root, "tenants", "tenant-a", "a.bak")));
    }

    [Fact]
    public async Task AMountLostAfterStartRefusesTheNextWriteOnly()
    {
        File.WriteAllText(_self, SelfLine());
        var provider = Provider(new CentralMountGuard(_root, selfMountInfoPath: _self));
        await Put(provider, "before.bak");

        File.WriteAllText(_self, "1 0 8:1 / / rw - ext4 /dev/sda1 rw\n");

        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(provider, "after.bak")));
        Assert.False(File.Exists(Path.Combine(_root, "tenants", "tenant-a", "after.bak")));
    }

    [Fact]
    public async Task ContainerBindMatchingTheHostMountIsAccepted()
    {
        File.WriteAllText(_self, SelfLine());
        File.WriteAllText(_host, HostLine());

        await Put(Provider(HostGuard()));
    }

    [Theory]
    [InlineData("0:77", "fuse.sshfs", "bp@nas:/srv")]
    [InlineData("0:50", "ext4", "bp@nas:/srv")]
    [InlineData("0:50", "fuse.sshfs", "bp@other:/srv")]
    public async Task AContainerBindThatDiffersFromTheHostMountIsStaleAndRefused(string device, string fs, string source)
    {
        File.WriteAllText(_self, SelfLine());
        File.WriteAllText(_host, HostLine(device, fs, source));

        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(HostGuard()))));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task AHostThatNoLongerHasTheMountRefusesTheWrite()
    {
        File.WriteAllText(_self, SelfLine());
        File.WriteAllText(_host, HostLine(point: "/srv/other"));

        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(HostGuard()))));
    }

    [Fact]
    public async Task AHostFileEqualToTheContainersOwnViewIsRejected()
    {
        File.WriteAllText(_self, SelfLine() + HostLine());
        File.WriteAllText(_host, SelfLine() + HostLine());

        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(HostGuard()))));
    }

    [Fact]
    public async Task AnUnreadableHostFileRefusesTheWrite()
    {
        File.WriteAllText(_self, SelfLine());

        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(HostGuard()))));
    }

    [Fact]
    public void ALaterMountOnTheSamePathHidesAnEarlierOneAndSpacesAreUnescaped()
    {
        var entries = "1 0 0:1 / /a\\040b rw - tmpfs old rw\n2 0 0:2 / /a\\040b rw - tmpfs new rw\n";

        Assert.Equal("0:2", CentralMountGuard.Find(entries, "/a b")!.Device);
        Assert.Null(CentralMountGuard.Find(entries, "/a"));
    }

    [Fact]
    public void HostFileAndMountPointAreGivenTogether()
    {
        Assert.Throws<ArgumentException>(() => new CentralMountGuard(_root, _host, null));
        Assert.Throws<ArgumentException>(() => new CentralMountGuard(_root, null, HostPoint));
    }
}
