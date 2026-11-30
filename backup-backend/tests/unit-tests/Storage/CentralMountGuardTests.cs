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
    private sealed class SyncProgress(Action<long> callback) : IProgress<long>
    {
        public void Report(long value) => callback(value);
    }

    [Theory]
    [InlineData("tmpfs", "tmpfs")]
    [InlineData("fuse.sshfs", "bp@other:/srv")]
    public async Task ExpectedSourceAndTypeRejectDifferentMounts(string fs, string source)
    {
        File.WriteAllText(_self, SelfLine(fs: fs, source: source));
        var guard = new CentralMountGuard(_root, selfMountInfoPath: _self, expectedSource: "bp@nas:/srv", expectedFsType: "fuse.sshfs");
        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(guard))));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task ARemountWithTheSameStableIdentityIsAccepted()
    {
        File.WriteAllText(_self, SelfLine());
        var guard = new CentralMountGuard(_root, selfMountInfoPath: _self, expectedSource: "bp@nas:/srv", expectedFsType: "fuse.sshfs");
        await Put(Provider(guard), "before.bak");
        File.WriteAllText(_self, SelfLine(device: "0:99").Replace("100 90", "101 90"));
        await Put(Provider(guard), "after.bak");
        Assert.True(File.Exists(Path.Combine(_root, "tenants", "tenant-a", "after.bak")));
    }

    [Fact]
    public async Task TheOptionalMarkerRejectsAnIdenticallyDescribedReplacement()
    {
        File.WriteAllText(_self, SelfLine());
        File.WriteAllText(Path.Combine(_root, ".backup-platform-mount-id"), "original\n");
        var guard = new CentralMountGuard(_root, selfMountInfoPath: _self, expectedMarker: "original");
        await Put(Provider(guard), "before.bak");
        File.WriteAllText(Path.Combine(_root, ".backup-platform-mount-id"), "replacement\n");
        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(guard), "after.bak")));
        Assert.False(File.Exists(Path.Combine(_root, "tenants", "tenant-a", "after.bak")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplacementDuringAWriteFailsPermanentlyEvenIfItsStableAttributesMatch(bool ioError)
    {
        File.WriteAllText(_self, SelfLine());
        var guard = new CentralMountGuard(_root, selfMountInfoPath: _self, expectedSource: "bp@nas:/srv", expectedFsType: "fuse.sshfs");
        var progress = new SyncProgress(_ =>
        {
            File.WriteAllText(_self, SelfLine(device: "0:99").Replace("100 90", "101 90"));
            if (ioError) throw new IOException("synthetic write failure");
        });
        var provider = Provider(guard);
        var error = await Assert.ThrowsAsync<StorageException>(() => provider.PutAsync(new StorageObjectKey("changed.bak"),
            new MemoryStream([1, 2, 3]), new StoragePutOptions(StorageOverwritePolicy.Fail), progress, CancellationToken.None));
        AssertRefused(error);
        Assert.False(File.Exists(Path.Combine(_root, "tenants", "tenant-a", "changed.bak")));
    }

    [Fact]
    public async Task ExpectedUuidMustResolveToTheMountedSource()
    {
        if (OperatingSystem.IsWindows()) return;
        var source = Path.Combine(_dir, "device");
        File.WriteAllText(source, "");
        var uuidDir = Path.Combine(_dir, "uuid");
        Directory.CreateDirectory(uuidDir);
        File.CreateSymbolicLink(Path.Combine(uuidDir, "1234-ABCD"), source);
        File.WriteAllText(_self, SelfLine(fs: "ext4", source: source));
        var guard = new CentralMountGuard(_root, selfMountInfoPath: _self, expectedSource: source, expectedFsType: "ext4",
            expectedUuid: "1234-ABCD", uuidDirectory: uuidDir);
        await Put(Provider(guard), "before.bak");
        File.Delete(Path.Combine(uuidDir, "1234-ABCD"));
        File.CreateSymbolicLink(Path.Combine(uuidDir, "1234-ABCD"), _self);
        AssertRefused(await Assert.ThrowsAsync<StorageException>(() => Put(Provider(guard), "after.bak")));
    }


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
