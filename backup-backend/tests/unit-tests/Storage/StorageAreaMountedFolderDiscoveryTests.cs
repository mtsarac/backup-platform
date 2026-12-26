using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.UnitTests.Storage;

public sealed class StorageAreaMountedFolderDiscoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Excludes_system_mounts_pseudo_filesystems_and_product_folders()
    {
        var mountInfo = new[]
        {
            "21 1 0:21 / / rw,relatime - overlay overlay rw",
            "22 21 0:5 / /proc rw,nosuid,nodev,noexec - proc proc rw",
            "23 21 0:22 / /sys ro,nosuid,nodev,noexec - sysfs sysfs ro",
            "24 21 0:23 / /dev rw,nosuid - tmpfs tmpfs rw",
            "25 21 0:24 / /run rw,nosuid,nodev - tmpfs tmpfs rw",
            "26 21 0:24 / /etc/hosts rw,relatime - ext4 /dev/sda1 rw",
            "27 21 8:1 / /app/dp-keys rw,relatime - ext4 /dev/sda1 rw",
            "28 21 8:1 / /app/agent-ca rw,relatime - ext4 /dev/sda1 rw",
            "29 21 8:1 / /app/recovery-kit rw,relatime - ext4 /dev/sda1 rw",
            "30 21 8:1 / /app/gdrive-staging rw,relatime - ext4 /dev/sda1 rw",
            "31 21 8:1 / /app/agent-updates rw,relatime - ext4 /dev/sda1 rw",
            "32 21 8:1 / /var/lib/postgresql/data rw,relatime - ext4 /dev/sda1 rw",
            "33 21 8:16 / /mnt/backups rw,relatime - ext4 /dev/sdb1 rw"
        };

        var excluded = new[]
        {
            "/app/dp-keys", "/app/agent-ca", "/app/recovery-kit",
            "/app/gdrive-staging", "/app/agent-updates", "/var/lib/postgresql"
        };

        var result = await StorageAreaMountedFolderDiscovery.DiscoverFromLinesAsync(
            mountInfo,
            path => IsAllowedByTestRule(path, excluded),
            [],
            (_, _) => new StorageAreaMountProbeResult(true, true, true, 1_000_000, 600_000));

        var item = Assert.Single(result);
        Assert.Equal(1_000_000, item.TotalBytes);
        Assert.Equal(600_000, item.FreeBytes);
        Assert.True(item.Usable);
        Assert.Null(item.UnusableReason);
        Assert.Null(item.UsedByAreaId);
    }

    [Fact]
    public async Task Marks_read_only_not_writable_already_used_and_overlapping_mounts_with_reasons()
    {
        var existingId = Guid.NewGuid();
        var existingAreas = new[]
        {
            new StorageAreaEntry(existingId, "Primary", "/mnt/used", "device:8:16", null, true, false, null, Now, Now)
        };
        var mountInfo = new[]
        {
            "33 21 8:16 / /mnt/used rw,relatime - ext4 /dev/sdb1 rw",
            "34 21 8:17 / /mnt/used/child rw,relatime - ext4 /dev/sdb2 rw",
            "35 21 8:18 / /mnt/readonly ro,relatime - ext4 /dev/sdc1 ro",
            "36 21 8:19 / /mnt/nowrite rw,relatime - ext4 /dev/sdd1 rw",
            "37 21 8:20 / /mnt/good rw,relatime - xfs /dev/sde1 rw"
        };

        var result = await StorageAreaMountedFolderDiscovery.DiscoverFromLinesAsync(
            mountInfo,
            path => path.StartsWith("/mnt/", StringComparison.Ordinal),
            existingAreas,
            (path, checkWrite) => path switch
            {
                "/mnt/nowrite" => new StorageAreaMountProbeResult(true, true, false, 500_000, 200_000),
                _ => new StorageAreaMountProbeResult(true, true, checkWrite, 1_000_000, 750_000)
            });

        Assert.Equal(5, result.Count);
        Assert.Equal("/mnt/good", result[0].Path);
        Assert.True(result[0].Usable);
        Assert.Null(result[0].UnusableReason);

        var nowrite = result.Single(item => item.Path == "/mnt/nowrite");
        Assert.False(nowrite.Usable);
        Assert.Equal(StorageAreaMountedFolderReasons.NotWritable, nowrite.UnusableReason);
        Assert.Equal(500_000, nowrite.TotalBytes);
        Assert.Equal(200_000, nowrite.FreeBytes);

        var readOnly = result.Single(item => item.Path == "/mnt/readonly");
        Assert.False(readOnly.Usable);
        Assert.Equal(StorageAreaMountedFolderReasons.ReadOnlyMount, readOnly.UnusableReason);

        var used = result.Single(item => item.Path == "/mnt/used");
        Assert.False(used.Usable);
        Assert.Equal(StorageAreaMountedFolderReasons.AlreadyUsed, used.UnusableReason);
        Assert.Equal(existingId, used.UsedByAreaId);

        var child = result.Single(item => item.Path == "/mnt/used/child");
        Assert.False(child.Usable);
        Assert.Equal(StorageAreaMountedFolderReasons.OverlapsExisting, child.UnusableReason);
        Assert.Equal(existingId, child.UsedByAreaId);
    }

    [Fact]
    public async Task Keeps_the_last_stacked_mount_and_unescapes_octal_spaces()
    {
        var mountInfo = new[]
        {
            "33 21 8:16 / /mnt/backup\\040pool ro,relatime - ext4 /dev/sdb1 ro",
            "34 33 8:17 / /mnt/backup\\040pool rw,relatime - ext4 /dev/sdc1 rw"
        };

        var result = await StorageAreaMountedFolderDiscovery.DiscoverFromLinesAsync(
            mountInfo,
            _ => true,
            [],
            (_, _) => new StorageAreaMountProbeResult(true, true, true, 2_000_000, 1_500_000));

        var item = Assert.Single(result);
        Assert.Equal("/mnt/backup pool", item.Path);
        Assert.Equal("/dev/sdc1", item.MountSource);
        Assert.True(item.Usable);
    }

    [Fact]
    public async Task Excludes_app_base_directory_exactly_without_hiding_storage_mounted_under_app()
    {
        var mountInfo = new[]
        {
            "30 21 8:1 / /app rw,relatime - ext4 /dev/sda1 rw",
            "31 21 8:1 / /app/dp-keys rw,relatime - ext4 /dev/sda1 rw",
            "32 21 8:16 / /app/e2e-storage rw,relatime - ext4 /dev/sdb1 rw"
        };

        var mounts = StorageAreaMountInfo.Parse(mountInfo);
        var result = await StorageAreaMountedFolderDiscovery.DiscoverFromLinesAsync(
            mountInfo,
            path => path != "/app" && !StorageRootPath.IsSameOrUnder(path, "/app/dp-keys"),
            [],
            (_, _) => new StorageAreaMountProbeResult(true, true, true, 1_000_000, 500_000));

        var item = Assert.Single(result);
        Assert.Equal("/app/e2e-storage", item.Path);
        Assert.True(item.Usable);
    }

    private static bool IsAllowedByTestRule(string path, string[] excluded)
    {
        if (path is "/" or "") return false;
        if (StorageAreaFolderPolicy.SystemMountPrefixes.Any(prefix => StorageRootPath.IsSameOrUnder(path, prefix))) return false;
        return !excluded.Any(blocked => StorageRootPath.Overlaps(path, blocked));
    }
}
