using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Backups;

public sealed record CentralAreaRoot(
    string Id,
    string RootDirectory,
    long? ReservedFreeBytes = null,
    CentralMountGuard? MountGuard = null,
    bool MountCheckRequired = false,
    string? MountSource = null);

public sealed record CentralAreaCapacity(
    string AreaId,
    string RootDirectory,
    long? TotalBytes,
    long? UsedBytes,
    long? FreeBytes,
    long ReservedFreeBytes,
    long AllocatableBytes,
    string Status,
    bool Available,
    string? UnavailableReason = null,
    string? Diagnostic = null);

public sealed record CentralVolumeCapacityState(
    string VolumeId,
    bool Shared,
    IReadOnlyList<CentralAreaCapacity> Areas,
    long? TotalBytes,
    long? UsedBytes,
    long? FreeBytes,
    long ReservedFreeBytes,
    long AllocatableBytes,
    string Status,
    bool UploadsAccepted);

public sealed record MountIdentity(string MountPoint, string Device, string Source);

public static class StorageAreaUnavailableReason
{
    public const string RootMissing = "root_missing";
    public const string NotMount = "not_mount";
    public const string NotWritable = "not_writable";
    public const string Unreadable = "unreadable";
    public const string MountSourceUnknown = "mount_source_unknown";
    public const string MountMismatch = "mount_mismatch";
    public const string ProbeTimeout = "probe_timeout";
}

public static class StorageAreaDiagnostic
{
    public const string OutOfSpace = "out_of_space";
}

public static class PhysicalVolumeIdentity
{
    public static string For(string rootDirectory)
    {
        var root = StorageRootPath.Canonicalize(rootDirectory);
        var mount = FindMountAt(root);
        return mount is null ? "root:" + (Path.GetPathRoot(root) ?? root) : "device:" + mount.Device;
    }

    public static MountIdentity? FindMountAt(string rootDirectory, string mountInfoPath = "/proc/self/mountinfo")
    {
        string root;
        try
        {
            root = StorageRootPath.Canonicalize(rootDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
        if (File.Exists(mountInfoPath))
        {
            try
            {
                return FindMount(File.ReadLines(mountInfoPath), root);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return FindDriveMount(root);
    }

    public static bool IsMountPoint(MountIdentity mount, string rootDirectory)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(mount.MountPoint),
            Path.TrimEndingDirectorySeparator(rootDirectory),
            comparison);
    }

    private static MountIdentity? FindDriveMount(string root)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            DriveInfo? best = null;
            var bestLength = -1;
            foreach (var drive in DriveInfo.GetDrives())
            {
                var point = Path.TrimEndingDirectorySeparator(drive.RootDirectory.FullName);
                if (point.Length == 0) point = drive.RootDirectory.FullName;
                var prefix = Path.EndsInDirectorySeparator(point) ? point : point + Path.DirectorySeparatorChar;
                if (!root.Equals(point, comparison) && !root.StartsWith(prefix, comparison)) continue;
                if (point.Length <= bestLength) continue;
                best = drive;
                bestLength = point.Length;
            }
            if (best is null) return null;
            var mountPoint = Path.TrimEndingDirectorySeparator(best.RootDirectory.FullName);
            if (mountPoint.Length == 0) mountPoint = best.RootDirectory.FullName;
            return new MountIdentity(mountPoint, best.Name, best.Name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static MountIdentity? FindMount(IEnumerable<string> mountInfo, string root)
    {
        MountIdentity? found = null;
        var matched = 0;
        foreach (var line in mountInfo)
        {
            var fields = line.Split(' ');
            if (fields.Length < 5) continue;
            var separator = Array.IndexOf(fields, "-", 5);
            if (separator < 0 || fields.Length < separator + 3) continue;
            var mountPoint = Unescape(fields[4]);
            if (!StorageRootPath.IsSameOrUnder(root, mountPoint) || mountPoint.Length <= matched) continue;
            matched = mountPoint.Length;
            found = new MountIdentity(mountPoint, fields[2], Unescape(fields[separator + 2]));
        }
        return found;
    }

    private static string Unescape(string field)
    {
        if (!field.Contains('\\')) return field;
        var builder = new System.Text.StringBuilder(field.Length);
        for (var index = 0; index < field.Length; index++)
        {
            if (field[index] == '\\' && index + 3 < field.Length
                && field[index + 1] is >= '0' and <= '7' && field[index + 2] is >= '0' and <= '7' && field[index + 3] is >= '0' and <= '7')
            {
                builder.Append((char)Convert.ToInt32(field.Substring(index + 1, 3), 8));
                index += 3;
            }
            else
            {
                builder.Append(field[index]);
            }
        }
        return builder.ToString();
    }
}

public static class CentralStorageAreas
{
    public const double DefaultReservedFreeRatio = 0.05;

    public static long DefaultReservedFreeBytes(long totalBytes) =>
        totalBytes <= 0 ? 0 : Math.Max(1L, (long)Math.Ceiling(totalBytes * DefaultReservedFreeRatio));

    public static string CapacityKey(StorageAreaEntry area) => area.Id.ToString("D");

    public static CentralAreaRoot CapacityRoot(StorageAreaEntry area) =>
        new(CapacityKey(area), area.RootDirectory, area.ReservedFreeBytes,
            area.MountCheckRequired ? new CentralMountGuard(area.RootDirectory, expectedSource: area.MountSource) : null,
            area.MountCheckRequired, area.MountSource);
}
