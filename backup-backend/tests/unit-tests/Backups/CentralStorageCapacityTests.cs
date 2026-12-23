using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.Api.Backups;
using BackupPlatform.Domain.Storage;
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

    private static BackupStorageOptions Options() => new();

    private static CentralAreaRoot Area(string root, long? reserved = null) => new(root, root, reserved);

    private static Func<IReadOnlyList<CentralAreaRoot>> Areas(params CentralAreaRoot[] areas) => () => areas;

    private static CentralStorageProvider Provider(string root) =>
        new(new CentralStorageOptions(root, "scope"));

    [Fact]
    public void SingleRootReportsDisplayAndAllocatableCapacitySeparately()
    {
        var root = Subdirectory("single");
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ => (1000, 400, 600), areas: Areas(Area(root, 100)));

        var volume = Assert.Single(client.ProbeVolumes());

        Assert.False(volume.Shared);
        var area = Assert.Single(volume.Areas);
        Assert.Equal(600, area.FreeBytes);
        Assert.Equal(100, area.ReservedFreeBytes);
        Assert.Equal(500, area.AllocatableBytes);
        Assert.Equal(500, volume.AllocatableBytes);
        Assert.True(volume.UploadsAccepted);

    }

    [Fact]
    public void TwoRootsOnTheSameVolumeShareOneAllocatableBudget()
    {
        var first = Subdirectory("first");
        var second = Subdirectory("second");
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ => (1000, 0, 500),
            areas: Areas(new CentralAreaRoot("first", first, 100), new CentralAreaRoot("second", second, 100)));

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
            Options(),
            queryCapacity: _ => (1000, 0, 500),
            areas: Areas(new CentralAreaRoot("first", first, 100), new CentralAreaRoot("second", second, 100)),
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
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ => (1000, 0, 500), areas: Areas(Area(root, 100)));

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

    [Theory]
    [InlineData(799, StorageCapacityStatus.Available)]
    [InlineData(800, StorageCapacityStatus.Warning)]
    [InlineData(801, StorageCapacityStatus.Warning)]
    [InlineData(899, StorageCapacityStatus.Warning)]
    [InlineData(900, StorageCapacityStatus.Critical)]
    [InlineData(901, StorageCapacityStatus.Critical)]
    public void AreaStatusMatchesTheThresholdBoundaries(long used, string expected)
    {
        var root = Subdirectory("threshold-" + used);
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ => (1000, used, 1000 - used), areas: Areas(Area(root)));

        var area = Assert.Single(Assert.Single(client.ProbeVolumes()).Areas);

        Assert.Equal(expected, area.Status);
        Assert.True(area.Available);
        Assert.Null(area.UnavailableReason);
    }

    [Fact]
    public void AFullAreaStaysAvailableWithAnOutOfSpaceDiagnostic()
    {
        var root = Subdirectory("full");
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ => (1000, 1000, 0), areas: Areas(Area(root)));

        var area = Assert.Single(Assert.Single(client.ProbeVolumes()).Areas);

        Assert.True(area.Available);
        Assert.Equal(StorageCapacityStatus.Critical, area.Status);
        Assert.Equal(StorageAreaDiagnostic.OutOfSpace, area.Diagnostic);
        Assert.Null(area.UnavailableReason);
    }

    [Fact]
    public void EveryCapacityReadProbesAgain()
    {
        var root = Subdirectory("live");
        var calls = 0;
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ =>
        {
            calls++;
            return (1000, calls, 1000 - calls);
        }, areas: Areas(Area(root)));

        Assert.Equal(1, Assert.Single(Assert.Single(client.ProbeVolumes()).Areas).UsedBytes);
        Assert.Equal(2, Assert.Single(Assert.Single(client.ProbeVolumes()).Areas).UsedBytes);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(null, StorageAreaUnavailableReason.MountSourceUnknown)]
    [InlineData("other", StorageAreaUnavailableReason.MountMismatch)]
    [InlineData("/", StorageAreaUnavailableReason.NotMount)]
    public void AMountCheckReportsOneUnavailableReason(string? source, string expected)
    {
        var root = Subdirectory("mount-" + (source ?? "unknown").Replace('/', '_'));
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ => (1000, 0, 1000),
            areas: Areas(new CentralAreaRoot("area", root, MountCheckRequired: true, MountSource: "expected")),
            mountIdentity: _ => source is null ? null : source == "/" ? new MountIdentity("/", "device", "/") : new MountIdentity(root, "device", source));

        var area = Assert.Single(Assert.Single(client.ProbeVolumes()).Areas);

        Assert.False(area.Available);
        Assert.Equal(StorageCapacityStatus.CapacityUnavailable, area.Status);
        Assert.Equal(expected, area.UnavailableReason);
        Assert.Null(area.Diagnostic);
    }

    [Fact]
    public void AMountCheckThatMatchesTheRootIsAvailable()
    {
        var root = Subdirectory("mount-match");
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ => (1000, 0, 1000),
            areas: Areas(new CentralAreaRoot("area", root, MountCheckRequired: true, MountSource: "expected")),
            mountIdentity: _ => new MountIdentity(root, "device", "expected"));

        var area = Assert.Single(Assert.Single(client.ProbeVolumes()).Areas);

        Assert.True(area.Available);
        Assert.Null(area.UnavailableReason);
    }

    [Fact]
    public void RootStatesReportDistinctUnavailableReasons()
    {
        var root = Subdirectory("states");
        var client = new CentralStorageCapacityClient(
            Options(), queryCapacity: _ => (1000, 0, 1000), areas: Areas(new CentralAreaRoot("area", root)));

        Directory.Delete(root);
        Assert.Equal(StorageAreaUnavailableReason.RootMissing, Assert.Single(Assert.Single(client.ProbeVolumes()).Areas).UnavailableReason);

        Directory.CreateDirectory(root);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                Assert.Equal(StorageAreaUnavailableReason.NotWritable, Assert.Single(Assert.Single(client.ProbeVolumes()).Areas).UnavailableReason);

                File.SetUnixFileMode(root, UnixFileMode.None);
                Assert.Equal(StorageAreaUnavailableReason.Unreadable, Assert.Single(Assert.Single(client.ProbeVolumes()).Areas).UnavailableReason);
            }
            finally
            {
                File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        Assert.True(Assert.Single(Assert.Single(client.ProbeVolumes()).Areas).Available);
    }

    [Fact]
    public void MountLookupReadsTheObservedMountTableWithoutAnOperatingSystemRule()
    {
        var root = Subdirectory("observed");
        var table = Path.Combine(_root, "mountinfo");
        File.WriteAllLines(table,
        [
            "36 35 98:0 / / rw,noatime - overlay overlay rw",
            $"37 36 8:1 / {root} rw - ext4 /dev/sdb1 rw"
        ]);

        Assert.Equal(new MountIdentity(root, "8:1", "/dev/sdb1"), PhysicalVolumeIdentity.FindMountAt(root, table));
        Assert.NotNull(PhysicalVolumeIdentity.FindMountAt(root, Path.Combine(_root, "no-mount-table")));
    }

    [Fact]
    public async Task TenantCapacityFollowsTheBoundAreaRoot()
    {
        var areaRoot = Subdirectory("area");
        var tenant = TenantId.New();
        var options = new BackupStorageOptions
        {
            Central = new BackupCentralStorageSettings
            {
                TenantScopes = new Dictionary<string, string> { [tenant.Value.ToString()] = "scope" }
            }
        };
        var probed = new List<string>();
        var client = new CentralStorageCapacityClient(options, new FixedStorages(Provider(areaRoot)),
            queryCapacity: path => { probed.Add(path); return (1000, 400, 600); });
        var connection = new StorageConnection(Guid.NewGuid(), tenant, "Central", "central",
            StorageOwnership.PlatformManaged, StorageQuotaScopes.Managed, new Dictionary<string, string>(), true, DateTimeOffset.UtcNow);

        var capacity = await client.QueryCapacityAsync(connection, CancellationToken.None);

        Assert.Equal<(long?, long?, long?)>((1000, 400, 600), capacity);
        Assert.Equal(Path.Combine(areaRoot, "tenants", "scope"), Assert.Single(probed));
    }

    [Fact]
    public void AMoveReservationCompetesWithUploadsOnItsVolumeAndTracksProgress()
    {
        var first = Subdirectory("move-first");
        var second = Subdirectory("move-second");
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ => (1000, 0, 500),
            areas: Areas(new CentralAreaRoot(firstId.ToString("D"), first, 100), new CentralAreaRoot(secondId.ToString("D"), second, 100)));
        var move = Guid.NewGuid();

        Assert.True(client.TryReserveMove(move, firstId, 200));
        Assert.Equal(100, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
        Assert.Equal(CentralSpaceDecision.InsufficientSpace, client.TryReserveUpload(Provider(second), 101, out _));
        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(second), 100, out var upload));
        upload!.Dispose();

        Assert.True(client.ReduceMoveReservation(move, 100));
        Assert.Equal(200, Assert.Single(client.ProbeVolumes()).AllocatableBytes);

        client.ReleaseMoveReservation(move);
        Assert.Equal(300, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
    }

    [Fact]
    public void AMoveOnOneVolumeDoesNotConsumeAnotherVolumesBudget()
    {
        var first = Subdirectory("move-volume-a");
        var second = Subdirectory("move-volume-b");
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var client = new CentralStorageCapacityClient(Options(), queryCapacity: _ => (1000, 0, 500),
            areas: Areas(new CentralAreaRoot(firstId.ToString("D"), first, 100), new CentralAreaRoot(secondId.ToString("D"), second, 100)),
            volumeIdentity: root => root == first ? "volume-a" : "volume-b");

        Assert.True(client.TryReserveMove(Guid.NewGuid(), firstId, 400));
        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(second), 400, out var upload));
        upload!.Dispose();
    }

    [Fact]
    public async Task AHangingVolumeLookupOnOneAreaDoesNotBlockAnother()
    {
        var hanging = Subdirectory("hanging-identity");
        var healthy = Subdirectory("healthy-identity");
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ => (1000, 0, 500),
            areas: Areas(Area(hanging, 100), Area(healthy, 100)),
            volumeIdentity: root =>
            {
                if (root == hanging)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(30));
                }
                return root == hanging ? "volume-hanging" : "volume-healthy";
            },
            probeWait: TimeSpan.FromMilliseconds(200));
        try
        {
            Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(healthy), 100, out var running));
            var hangingUpload = Task.Run(() =>
            {
                var decision = client.TryReserveUpload(Provider(hanging), 100, out var lease);
                return (decision, lease);
            });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var second = await Task.Run(() =>
            {
                var decision = client.TryReserveUpload(Provider(healthy), 100, out var lease);
                return (decision, lease);
            }).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(CentralSpaceDecision.Accepted, second.decision);
            second.lease!.Dispose();

            Assert.True(await Task.Run(() => running!.CheckProgress(50)).WaitAsync(TimeSpan.FromSeconds(5)));
            running!.Dispose();

            var hangingResult = await hangingUpload.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(CentralSpaceDecision.Unavailable, hangingResult.decision);
            Assert.Null(hangingResult.lease);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task AHangingCapacityQueryOnOneAreaDoesNotBlockAnother()
    {
        var hanging = Subdirectory("hanging-query");
        var healthy = Subdirectory("healthy-query");
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: path =>
            {
                if (path == hanging)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(30));
                }
                return (1000, 0, 500);
            },
            areas: Areas(Area(hanging, 100), Area(healthy, 100)),
            volumeIdentity: root => root == hanging ? "volume-hanging" : "volume-healthy",
            probeWait: TimeSpan.FromMilliseconds(200));
        try
        {
            Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(healthy), 100, out var running));
            var hangingUpload = Task.Run(() =>
            {
                var decision = client.TryReserveUpload(Provider(hanging), 100, out var lease);
                return (decision, lease);
            });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var second = await Task.Run(() =>
            {
                var decision = client.TryReserveUpload(Provider(healthy), 100, out var lease);
                return (decision, lease);
            }).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(CentralSpaceDecision.Accepted, second.decision);
            second.lease!.Dispose();

            Assert.True(await Task.Run(() => running!.CheckProgress(50)).WaitAsync(TimeSpan.FromSeconds(5)));
            running!.Dispose();

            var volumes = await Task.Run(() => client.ProbeVolumes([Area(healthy, 100)])).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(Assert.Single(volumes).UploadsAccepted);

            var hangingResult = await hangingUpload.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(CentralSpaceDecision.Unavailable, hangingResult.decision);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task AHangingProbeIsSharedAndEndsAtTheTimeLimit()
    {
        var hanging = Subdirectory("time-limit");
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var starts = 0;
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ =>
            {
                Interlocked.Increment(ref starts);
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30));
                return (1000, 0, 500);
            },
            areas: Areas(Area(hanging, 100)),
            volumeIdentity: _ => "volume",
            probeWait: TimeSpan.FromMilliseconds(200));
        try
        {
            var first = Task.Run(() => client.TryReserveUpload(Provider(hanging), 100, out _));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

            var second = await Task.Run(() => client.TryReserveUpload(Provider(hanging), 100, out _)).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(CentralSpaceDecision.Unavailable, second);
            Assert.Equal(CentralSpaceDecision.Unavailable, await first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, Volatile.Read(ref starts));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task CheckProgressOnAHangingVolumeEndsAtTheTimeLimitAndTheLeaseReleases()
    {
        var hanging = Subdirectory("progress-hang");
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var hang = 0;
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: path =>
            {
                if (Volatile.Read(ref hang) == 1 && path == hanging)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(30));
                }
                return (1000, 0, 500);
            },
            areas: Areas(Area(hanging, 100)),
            volumeIdentity: _ => "volume",
            probeWait: TimeSpan.FromMilliseconds(200));
        Assert.Equal(CentralSpaceDecision.Accepted, client.TryReserveUpload(Provider(hanging), 300, out var lease));
        Volatile.Write(ref hang, 1);
        try
        {
            Assert.False(await Task.Run(() => lease!.CheckProgress(100)).WaitAsync(TimeSpan.FromSeconds(5)));
            Volatile.Write(ref hang, 0);
            lease!.Dispose();

            Assert.Equal(400, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
        }
        finally
        {
            Volatile.Write(ref hang, 0);
            release.Set();
        }
    }

    [Fact]
    public void AVolumeChangeDuringTheProbeRefusesTheReservation()
    {
        var root = Subdirectory("changing-volume");
        var calls = 0;
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ => (1000, 0, 1000),
            areas: Areas(Area(root, 100)),
            volumeIdentity: _ => Interlocked.Increment(ref calls) % 2 == 1 ? "volume-a" : "volume-b");

        Assert.Equal(CentralSpaceDecision.Unavailable, client.TryReserveUpload(Provider(root), 100, out _));
    }

    [Fact]
    public async Task ParallelReservationsAcrossTwoAreasOnOneVolumeNeverExceedTheBudget()
    {
        var first = Subdirectory("parallel-first");
        var second = Subdirectory("parallel-second");
        long written = 0;
        var client = new CentralStorageCapacityClient(
            Options(),
            queryCapacity: _ => (1000, Volatile.Read(ref written), 1000 - Volatile.Read(ref written)),
            areas: Areas(Area(first, 100), Area(second, 100)),
            volumeIdentity: _ => "one-volume",
            probeWait: TimeSpan.FromSeconds(5));

        var attempts = Enumerable.Range(0, 200).Select(index => Task.Run(() =>
        {
            var root = index % 2 == 0 ? first : second;
            if (client.TryReserveUpload(Provider(root), 10, out var lease) != CentralSpaceDecision.Accepted) return;
            using (lease)
            {
                Interlocked.Add(ref written, 5);
                lease!.CheckProgress(5);
            }
        })).ToArray();
        await Task.WhenAll(attempts);

        Assert.True(written > 0);
        Assert.True(written <= 800, $"wrote {written} bytes over a budget of 800");
        Assert.Equal(800 - written, Assert.Single(client.ProbeVolumes()).AllocatableBytes);
    }

    private sealed class FixedStorages(IStorageProvider provider) : IBackupStorageResolver
    {
        public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget) =>
            storageProvider == "central" ? provider : null;

        public IReadOnlyList<BackupManagedStorage> ManagedStorages => [];
    }
}
