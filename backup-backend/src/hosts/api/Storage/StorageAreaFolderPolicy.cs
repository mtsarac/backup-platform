using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Storage;

public sealed record StorageAreaFolderPolicyKey(string Key, bool IsFilePath);

public sealed class StorageAreaFolderPolicy(IConfiguration configuration)
{
    public static readonly IReadOnlyList<StorageAreaFolderPolicyKey> ConfigurationKeys =
    [
        new("Secrets:DataProtection:KeysDirectory", false),
        new("Secrets:DataProtection:CertificatePath", true),
        new("Secrets:DataProtection:PreviousCertificatePaths", true),
        new("Encryption:PlatformRecoveryKitDirectory", false),
        new("AgentSecurity:Mtls:IssuerDirectory", false),
        new("AgentSecurity:Mtls:IssuerPfxPath", true),
        new("GoogleDrive:StagingDirectory", false),
        new("AgentDistribution:PackagesDirectory", false),
        new("AgentUpdates:PackagesDirectory", false),
        new("Audit:SigningKeyPemPath", true)
    ];

    public static readonly HashSet<string> ExcludedFsTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "proc", "sysfs", "tmpfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "mqueue",
        "hugetlbfs", "debugfs", "tracefs", "securityfs", "pstore", "efivarfs", "autofs",
        "rpc_pipefs", "fusectl", "configfs", "bpf", "overlay", "squashfs", "nsfs", "ramfs",
        "binfmt_misc", "sockfs", "pipefs", "anon_inodefs", "selinuxfs", "fuse.lxcfs"
    };

    public static readonly string[] SystemMountPrefixes =
    [
        "/proc", "/sys", "/dev", "/run", "/etc", "/usr", "/bin", "/sbin", "/lib", "/lib64",
        "/boot", "/root", "/tmp", "/var/run", "/var/lock", "/var/log", "/var/cache",
        "/var/lib/apt", "/var/lib/dpkg", "/var/lib/postgresql", "/var/lib/postgres"
    ];

    private static readonly string[] DefaultProductFolders =
    [
        "/app/dp-keys", "/app/agent-ca", "/app/recovery-kit", "/app/gdrive-staging",
        "/app/agent-dist", "/app/agent-updates", "/run/data-protection",
        "/var/lib/postgresql", "/var/lib/postgres"
    ];

    public IReadOnlyDictionary<string, StorageAreaMount> LoadMounts()
    {
        if (!StorageAreaMountInfo.TryRead(configuration, out var lines, out var path))
            throw new StorageAreaMountInfoException($"Mount info file is missing at {path}.");
        return StorageAreaMountInfo.Parse(lines);
    }

    public bool IsAllowed(string? path, IReadOnlyDictionary<string, StorageAreaMount> mounts)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || !Path.IsPathFullyQualified(path)) return false;
        string canonical;
        try
        {
            canonical = StorageRootPath.Canonicalize(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
        if (canonical is "/" or "") return false;
        var exactExcluded = Canonicalize(AppContext.BaseDirectory);
        if (string.Equals(canonical, exactExcluded, StringComparison.Ordinal)) return false;
        var mount = StorageAreaMountInfo.FindAt(mounts, canonical);
        if (mount is null || ExcludedFsTypes.Contains(mount.FsType)) return false;
        if (SystemMountPrefixes.Any(prefix => StorageRootPath.IsSameOrUnder(mount.MountPoint, prefix))) return false;

        foreach (var product in ProductFolders())
        {
            if (StorageRootPath.Overlaps(canonical, product)) return false;
            var productMount = StorageAreaMountInfo.FindAt(mounts, product);
            if (productMount is null || !string.Equals(productMount.Device, mount.Device, StringComparison.Ordinal)) continue;
            var candidateDevicePath = StorageAreaMountInfo.DevicePath(mount, canonical);
            var productDevicePath = StorageAreaMountInfo.DevicePath(productMount, product);
            if (StorageRootPath.Overlaps(candidateDevicePath, productDevicePath)) return false;
        }
        return true;
    }

    public IReadOnlyList<string> ProductFolders()
    {
        var paths = new List<string>(DefaultProductFolders);
        foreach (var key in ConfigurationKeys)
        {
            if (key.Key == "Secrets:DataProtection:PreviousCertificatePaths")
            {
                var previous = configuration.GetSection(key.Key).Get<string[]>();
                if (previous is not null)
                {
                    foreach (var cert in previous) AddParent(paths, cert);
                }
                continue;
            }
            var value = configuration[key.Key];
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (key.IsFilePath) AddParent(paths, value);
            else AddDirectory(paths, value);
        }
        return paths.Select(Canonicalize).Distinct(StringComparer.Ordinal).ToArray();
    }

    private void AddDirectory(List<string> target, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) target.Add(StorageAreaMountInfo.TrimTrailingSeparator(MakeAbsolute(value)));
    }

    private void AddParent(List<string> target, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        var absolute = MakeAbsolute(filePath);
        var parent = Path.GetDirectoryName(StorageAreaMountInfo.TrimTrailingSeparator(absolute));
        if (!string.IsNullOrWhiteSpace(parent)) target.Add(StorageAreaMountInfo.TrimTrailingSeparator(parent));
    }

    private static string MakeAbsolute(string value) =>
        Path.IsPathFullyQualified(value) ? Path.GetFullPath(value) : Path.GetFullPath(value, AppContext.BaseDirectory);

    private static string Canonicalize(string path)
    {
        try
        {
            return StorageRootPath.Canonicalize(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return StorageAreaMountInfo.TrimTrailingSeparator(MakeAbsolute(path));
        }
    }
}
