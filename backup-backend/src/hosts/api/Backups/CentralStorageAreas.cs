using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Backups;

public sealed record CentralAreaRoot(
    string Id,
    string RootDirectory,
    long? ReservedFreeBytes = null,
    CentralMountGuard? MountGuard = null);

public sealed record CentralAreaCapacity(
    string AreaId,
    string RootDirectory,
    long? TotalBytes,
    long? UsedBytes,
    long? FreeBytes,
    long ReservedFreeBytes,
    long AllocatableBytes,
    string Status,
    bool Available);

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

public static class PhysicalVolumeIdentity
{
    public static string For(string rootDirectory)
    {
        var root = StorageRootPath.Canonicalize(rootDirectory);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var mount = FindMount(File.ReadLines("/proc/self/mountinfo"), root);
                if (mount is not null) return "device:" + mount.Device;
            }
            catch (IOException)
            {
            }
        }
        return "root:" + (Path.GetPathRoot(root) ?? root);
    }

    public static string? MountSourceFor(string rootDirectory, string mountInfoPath = "/proc/self/mountinfo")
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            return FindMount(File.ReadLines(mountInfoPath), StorageRootPath.Canonicalize(rootDirectory))?.Source;
        }
        catch (IOException)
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
