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

public static class PhysicalVolumeIdentity
{
    public static string For(string rootDirectory)
    {
        var root = Canonical(rootDirectory);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var device = FindDevice(File.ReadLines("/proc/self/mountinfo"), root);
                if (device is not null) return "device:" + device;
            }
            catch (IOException)
            {
            }
        }
        return "root:" + (Path.GetPathRoot(root) ?? root);
    }

    private static string? FindDevice(IEnumerable<string> mountInfo, string root)
    {
        string? device = null;
        var matched = 0;
        foreach (var line in mountInfo)
        {
            var fields = line.Split(' ');
            if (fields.Length < 5) continue;
            var mountPoint = Unescape(fields[4]);
            if (!Under(root, mountPoint) || mountPoint.Length <= matched) continue;
            matched = mountPoint.Length;
            device = fields[2];
        }
        return device;
    }

    private static bool Under(string path, string directory)
    {
        var prefix = directory.Length > 1 ? directory.TrimEnd('/') : directory;
        if (path == prefix) return true;
        return path.StartsWith(prefix.Length == 1 ? prefix : prefix + "/", StringComparison.Ordinal);
    }

    private static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (root is null) return Path.TrimEndingDirectorySeparator(full);
        var resolved = root;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, segment);
            if (Directory.Exists(resolved))
                resolved = new DirectoryInfo(resolved).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? resolved;
        }
        return Path.TrimEndingDirectorySeparator(resolved);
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
