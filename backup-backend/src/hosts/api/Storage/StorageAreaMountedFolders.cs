using System.Text;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Storage;

public static class StorageAreaMountedFolderReasons
{
    public const string NotDirectory = "not_directory";
    public const string Unreadable = "unreadable";
    public const string NotWritable = "not_writable";
    public const string ReadOnlyMount = "read_only_mount";
    public const string AlreadyUsed = "already_used";
    public const string OverlapsExisting = "overlaps_existing";
}

public sealed record StorageAreaMountedFolderView(
    string Path,
    string? MountSource,
    long? TotalBytes,
    long? FreeBytes,
    bool Usable,
    string? UnusableReason,
    Guid? UsedByAreaId);

public sealed record StorageAreaMountProbeResult(
    bool IsDirectory,
    bool CanRead,
    bool CanWrite,
    long? TotalBytes,
    long? FreeBytes);

public sealed class StorageAreaMountedFolderDiscovery(
    IConfiguration configuration,
    IStorageAreaCatalog catalog,
    ILogger<StorageAreaMountedFolderDiscovery> logger)
{
    private static readonly HashSet<string> ExcludedFsTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "proc", "sysfs", "tmpfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "mqueue",
        "hugetlbfs", "debugfs", "tracefs", "securityfs", "pstore", "efivarfs", "autofs",
        "rpc_pipefs", "fusectl", "configfs", "bpf", "overlay", "squashfs", "nsfs", "ramfs",
        "binfmt_misc", "sockfs", "pipefs", "anon_inodefs", "selinuxfs", "fuse.lxcfs"
    };

    private static readonly string[] SystemMountPrefixes =
    [
        "/proc", "/sys", "/dev", "/run", "/etc", "/usr", "/bin", "/sbin", "/lib", "/lib64",
        "/boot", "/root", "/tmp", "/var/run", "/var/lock", "/var/log", "/var/cache",
        "/var/lib/apt", "/var/lib/dpkg", "/var/lib/postgresql", "/var/lib/postgres"
    ];

    public IReadOnlyList<StorageAreaMountedFolderView> List()
    {
        var mountInfoPath = configuration["Storage:Areas:MountInfoPath"];
        if (string.IsNullOrWhiteSpace(mountInfoPath)) mountInfoPath = "/proc/self/mountinfo";
        if (!File.Exists(mountInfoPath)) return [];

        string[] lines;
        try
        {
            lines = File.ReadAllLines(mountInfoPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Failed to read mount table at {MountInfoPath}.", mountInfoPath);
            throw;
        }

        return DiscoverFromLines(
            lines,
            CollectProductExcludedPaths(),
            catalog.Areas,
            ProbeFilesystem,
            exactExcludedPaths: [AppContext.BaseDirectory]);
    }

    public static IReadOnlyList<StorageAreaMountedFolderView> DiscoverFromLines(
        IEnumerable<string> mountInfoLines,
        IEnumerable<string> productExcludedPaths,
        IReadOnlyList<StorageAreaEntry> existingAreas,
        Func<string, StorageAreaMountProbeResult> probe,
        IEnumerable<string>? exactExcludedPaths = null)
    {
        var excluded = NormalizeExcluded(productExcludedPaths);
        var exactExcluded = NormalizeExactExcluded(exactExcludedPaths);
        var byMountPoint = new Dictionary<string, ParsedMount>(StringComparer.Ordinal);

        foreach (var line in mountInfoLines)
        {
            var parsed = ParseLine(line);
            if (parsed is null) continue;
            byMountPoint[parsed.MountPoint] = parsed;
        }

        var results = new List<StorageAreaMountedFolderView>();
        foreach (var mount in byMountPoint.Values)
        {
            if (IsExcludedMount(mount, excluded, exactExcluded)) continue;

            var probed = probe(mount.MountPoint);
            var (reason, usedByAreaId) = EvaluateUsability(mount, probed, existingAreas);
            results.Add(new StorageAreaMountedFolderView(
                mount.MountPoint,
                string.IsNullOrWhiteSpace(mount.Source) ? null : mount.Source,
                probed.TotalBytes,
                probed.FreeBytes,
                reason is null,
                reason,
                usedByAreaId));
        }

        results.Sort((left, right) =>
        {
            var usableOrder = right.Usable.CompareTo(left.Usable);
            return usableOrder != 0 ? usableOrder : string.Compare(left.Path, right.Path, StringComparison.Ordinal);
        });
        return results;
    }

    private IReadOnlyList<string> CollectProductExcludedPaths()
    {
        var paths = new List<string>
        {
            Path.GetTempPath(),
            "/app/dp-keys",
            "/app/agent-ca",
            "/app/recovery-kit",
            "/app/gdrive-staging",
            "/app/agent-dist",
            "/app/agent-updates",
            "/run/data-protection",
            "/var/lib/postgresql",
            "/var/lib/postgres"
        };

        AddDirectory(paths, configuration["Secrets:DataProtection:KeysDirectory"]);
        AddParentDirectory(paths, configuration["Secrets:DataProtection:CertificatePath"]);
        var previousCerts = configuration.GetSection("Secrets:DataProtection:PreviousCertificatePaths").Get<string[]>();
        if (previousCerts is not null)
        {
            foreach (var cert in previousCerts) AddParentDirectory(paths, cert);
        }
        AddDirectory(paths, configuration["Encryption:PlatformRecoveryKitDirectory"]);
        AddDirectory(paths, configuration["AgentSecurity:Mtls:IssuerDirectory"]);
        AddParentDirectory(paths, configuration["AgentSecurity:Mtls:IssuerPfxPath"]);
        AddDirectory(paths, configuration["GoogleDrive:StagingDirectory"]);
        AddDirectory(paths, configuration["AgentDistribution:PackagesDirectory"]);
        AddDirectory(paths, configuration["AgentUpdates:PackagesDirectory"]);
        AddParentDirectory(paths, configuration["Audit:SigningKeyPemPath"]);
        return paths;
    }

    private static void AddDirectory(List<string> target, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) target.Add(value);
    }

    private static void AddParentDirectory(List<string> target, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parent)) target.Add(parent);
    }

    private static string[] NormalizeExcluded(IEnumerable<string> paths)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prefix in SystemMountPrefixes) result.Add(prefix);
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw)) continue;
            var normalized = TrimTrailingSeparator(raw);
            if (normalized is not ("/" or "")) result.Add(normalized);
        }
        return result.ToArray();
    }

    private static HashSet<string> NormalizeExactExcluded(IEnumerable<string>? paths)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (paths is null) return result;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw)) continue;
            var normalized = TrimTrailingSeparator(raw);
            if (normalized is not ("/" or "")) result.Add(normalized);
        }
        return result;
    }

    private static bool IsExcludedMount(ParsedMount mount, string[] excluded, HashSet<string> exactExcluded)
    {
        if (mount.MountPoint is "/" or "") return true;
        if (ExcludedFsTypes.Contains(mount.FsType)) return true;
        if (exactExcluded.Contains(mount.MountPoint)) return true;
        foreach (var blocked in excluded)
        {
            if (StorageRootPath.IsSameOrUnder(mount.MountPoint, blocked)) return true;
        }
        return false;
    }

    private static (string? Reason, Guid? UsedByAreaId) EvaluateUsability(
        ParsedMount mount,
        StorageAreaMountProbeResult probe,
        IReadOnlyList<StorageAreaEntry> existingAreas)
    {
        foreach (var area in existingAreas)
        {
            var areaRoot = TrimTrailingSeparator(area.RootDirectory);
            if (string.Equals(mount.MountPoint, areaRoot, StringComparison.Ordinal))
                return (StorageAreaMountedFolderReasons.AlreadyUsed, area.Id);
            if (StorageRootPath.Overlaps(mount.MountPoint, areaRoot))
                return (StorageAreaMountedFolderReasons.OverlapsExisting, area.Id);
        }
        if (!probe.IsDirectory) return (StorageAreaMountedFolderReasons.NotDirectory, null);
        if (mount.IsReadOnly) return (StorageAreaMountedFolderReasons.ReadOnlyMount, null);
        if (!probe.CanRead) return (StorageAreaMountedFolderReasons.Unreadable, null);
        if (!probe.CanWrite) return (StorageAreaMountedFolderReasons.NotWritable, null);
        return (null, null);
    }

    private static StorageAreaMountProbeResult ProbeFilesystem(string mountPoint)
    {
        if (!Directory.Exists(mountPoint)) return new(false, false, false, null, null);
        long? totalBytes = null;
        long? freeBytes = null;
        try
        {
            var capacity = FileSystemCapacity.Query(mountPoint);
            totalBytes = capacity.TotalBytes;
            freeBytes = capacity.FreeBytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            totalBytes = null;
            freeBytes = null;
        }
        var canRead = StorageAreaRoot.CanRead(mountPoint);
        var canWrite = canRead && StorageAreaRoot.CanWrite(mountPoint);
        return new(true, canRead, canWrite, totalBytes, freeBytes);
    }

    private static ParsedMount? ParseLine(string line)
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
            || superOptions.Contains("ro", StringComparer.Ordinal);
        return new ParsedMount(mountPoint, fields[separator + 1], Unescape(fields[separator + 2]), isReadOnly);
    }

    private static string TrimTrailingSeparator(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed.Length == 0 ? "/" : trimmed;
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

    private sealed record ParsedMount(string MountPoint, string FsType, string Source, bool IsReadOnly);
}
