using System.Text;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Storage;

public sealed record StorageAreaMount(
    string MountPoint, string Device, string Root, string FsType, string Source,
    bool IsReadOnly, string[] MountOptions, string[] SuperOptions);

public static class StorageAreaMountInfo
{
    public static string PathFor(IConfiguration configuration) =>
        configuration["Storage:Areas:MountInfoPath"] is { Length: > 0 } configured ? configured : "/proc/self/mountinfo";

    public static bool TryRead(IConfiguration configuration, out string[] lines, out string path)
    {
        path = PathFor(configuration);
        try
        {
            if (!File.Exists(path))
            {
                lines = [];
                return false;
            }
            lines = File.ReadAllLines(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StorageAreaMountInfoException("Could not read the container mount table.", exception);
        }
    }

    public static IReadOnlyDictionary<string, StorageAreaMount> Parse(IEnumerable<string> lines)
    {
        var byMountPoint = new Dictionary<string, StorageAreaMount>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var parsed = ParseLine(line);
            if (parsed is not null) byMountPoint[parsed.MountPoint] = parsed;
        }
        return byMountPoint;
    }

    public static StorageAreaMount? FindAt(IReadOnlyDictionary<string, StorageAreaMount> mounts, string path)
    {
        var normalized = TrimTrailingSeparator(path);
        StorageAreaMount? best = null;
        foreach (var mount in mounts.Values)
        {
            if (!StorageRootPath.IsSameOrUnder(normalized, mount.MountPoint)) continue;
            if (best is null || mount.MountPoint.Length > best.MountPoint.Length) best = mount;
        }
        return best;
    }

    public static string DevicePath(StorageAreaMount mount, string path)
    {
        var normalized = TrimTrailingSeparator(path);
        var suffix = normalized == mount.MountPoint ? "" : normalized[mount.MountPoint.Length..];
        var combined = mount.Root == "/" ? suffix : mount.Root + suffix;
        return combined.Length == 0 ? "/" : TrimTrailingSeparator(combined);
    }

    public static string TrimTrailingSeparator(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed.Length == 0 ? "/" : trimmed;
    }

    private static StorageAreaMount? ParseLine(string line)
    {
        var fields = line.Split(' ');
        if (fields.Length < 6) return null;
        var separator = Array.IndexOf(fields, "-", 6);
        if (separator < 0 || fields.Length < separator + 3) return null;
        var mountPoint = TrimTrailingSeparator(Unescape(fields[4]));
        if (string.IsNullOrEmpty(mountPoint)) return null;
        var mountOptions = fields[5].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var superOptions = fields.Length > separator + 3
            ? fields[separator + 3].Split(',', StringSplitOptions.RemoveEmptyEntries)
            : [];
        var isReadOnly = mountOptions.Contains("ro", StringComparer.Ordinal)
            || superOptions.Contains("ro", StringComparer.OrdinalIgnoreCase);
        return new StorageAreaMount(
            mountPoint,
            fields[2],
            TrimTrailingSeparator(Unescape(fields[3])),
            fields[separator + 1],
            Unescape(fields[separator + 2]),
            isReadOnly,
            mountOptions,
            superOptions);
    }

    private static string Unescape(string field)
    {
        if (!field.Contains('\\')) return field;
        var builder = new StringBuilder(field.Length);
        for (var index = 0; index < field.Length; index++)
        {
            if (field[index] == '\\' && index + 3 < field.Length
                && field[index + 1] is >= '0' and <= '7'
                && field[index + 2] is >= '0' and <= '7'
                && field[index + 3] is >= '0' and <= '7')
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

public sealed class StorageAreaMountInfoException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
