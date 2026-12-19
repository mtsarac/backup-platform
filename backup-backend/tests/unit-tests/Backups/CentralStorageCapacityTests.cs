using BackupPlatform.Api.Backups;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.UnitTests.Backups;

public sealed class CentralStorageCapacityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bp-capacity-" + Guid.NewGuid().ToString("N"));

    public CentralStorageCapacityTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Subdirectory(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static BackupStorageOptions Options(string root, long? reserved = null) =>
        new() { Central = new BackupCentralStorageSettings { RootDirectory = root, ReservedFreeBytes = reserved } };

    private static CentralStorageProvider Provider(string root) =>
        new(new CentralStorageOptions(root, "scope"));

    [Fact]
    public void SingleRootReportsDisplayAndAllocatableCapacitySeparately()
    {
        var root = Subdirectory("single");
        var client = new CentralStorageCapacityClient(Options(root, reserved: 100), queryCapacity: _ => (1000, 400, 600));

        var volume = Assert.Single(client.ProbeVolumes());

        Assert.False(volume.Shared);
        var area = Assert.Single(volume.Areas);
        Assert.Equal(600, area.FreeBytes);
        Assert.Equal(100, area.ReservedFreeBytes);
        Assert.Equal(500, area.AllocatableBytes);
        Assert.Equal(500, volume.AllocatableBytes);
        Assert.True(volume.UploadsAccepted);

        var legacy = client.ProbeVolume();
        Assert.True(legacy.Configured);
        Assert.Equal(1000, legacy.TotalBytes);
        Assert.Equal(400, legacy.UsedBytes);
        Assert.Equal(600, legacy.FreeBytes);
        Assert.Equal(100, legacy.ReservedFreeBytes);
        Assert.True(legacy.UploadsAccepted);
    }

    [Fact]
    public void TwoRootsOnTheSameVolumeShareOneAllocatableBudget()
    {
        var first = Subdirectory("first");
        var second = Subdirectory("second");
        var client = new CentralStorageCapacityClient(
            Options(first),
            queryCapacity: _ => (1000, 0, 500),
            areas: () =>
            [
                new CentralAreaRoot("first", first, 100),
                new CentralAreaRoot("second", second, 100)
            ]);

        var volume = Assert.Single(client.ProbeVolumes());
        Assert.True(volume.Shared);
        Assert.Equal(2, volume.Areas.Count);
        Assert.Equal(300, volume.AllocatableBytes);

        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(first), 250, out var firstLease));
        using (firstLease)
        {
            Assert.Equal(CentralSpaceDecision.InsufficientSpace, client.TryReserveUpload(Provider(second), 100, out _));
            Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(second), 50, out var secondLease));
            secondLease!.Dispose();
            Assert.Equal(50, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
        }

        Assert.Equal(300, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
    }

    [Fact]
    public void RootsOnDifferentVolumesHaveIndependentBudgets()
    {
        var first = Subdirectory("volume-a");
        var second = Subdirectory("volume-b");
        var client = new CentralStorageCapacityClient(
            Options(first),
            queryCapacity: _ => (1000, 0, 500),
            areas: () =>
            [
                new CentralAreaRoot("first", first, 100),
                new CentralAreaRoot("second", second, 100)
            ],
            volumeIdentity: root => root == first ? "volume-a" : "volume-b");

        var volumes = client.ProbeVolumes();
        Assert.Equal(2, volumes.Count);
        Assert.All(volumes, volume => Assert.False(volume.Shared));
        Assert.All(volumes, volume => Assert.Equal(400, volume.AllocatableBytes));

        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(first), 400, out var firstLease));
        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(second), 400, out var secondLease));
        firstLease!.Dispose();
        secondLease!.Dispose();
    }

    [Fact]
    public void ReservationIsConsumedAsBytesAreWrittenAndReleasedWhenTheUploadEnds()
    {
        var root = Subdirectory("streamed");
        var client = new CentralStorageCapacityClient(Options(root, reserved: 100), queryCapacity: _ => (1000, 0, 500));

        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(root), 300, out var lease));
        Assert.Equal(100, Assert.Single(client.ProbeVolumes()).AllocatableBytes);

        Assert.True(lease!.CheckProgress(120));
        Assert.Equal(220, Assert.Single(client.ProbeVolumes()).AllocatableBytes);

        Assert.True(lease.CheckProgress(300));
        Assert.Equal(400, Assert.Single(client.ProbeVolumes()).AllocatableBytes);

        lease.Dispose();
        Assert.Equal(400, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
    }

    [Fact]
    public void PhysicalVolumeIdentityIsEqualForTwoDirectoriesOnOneVolume()
    {
        var first = Subdirectory("device-first");
        var second = Subdirectory("device-second");

        Assert.Equal(PhysicalVolumeIdentity.For(first), PhysicalVolumeIdentity.For(second));
    }
}
