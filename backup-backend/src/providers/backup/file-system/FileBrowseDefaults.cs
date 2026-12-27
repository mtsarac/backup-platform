namespace BackupPlatform.BackupProviders.FileSystem;

public static class FileBrowseDefaults
{
    public const string LinuxRootReference = "computer";

    public static IReadOnlyList<string> LinuxExcluded() =>
    [
        "/proc", "/sys", "/dev", "/run", "/tmp", "/var/tmp", "/lost+found",
        "/etc/backup-platform-agent*", "/opt/backup-platform-agent*", "/var/lib/backup-platform-agent*"
    ];

    public static IReadOnlyList<string> WindowsExcluded()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        }.Where(path => !string.IsNullOrWhiteSpace(path));
        return roots.SelectMany(root => new[] { Path.Combine(root, "BackupAgent*"), Path.Combine(root, "BackupAgentData*") }).ToArray();
    }

    public static IReadOnlyList<string> ExcludedFor(bool isWindows) => isWindows ? WindowsExcluded() : LinuxExcluded();

    public static IReadOnlyDictionary<string, FileSystemRoot> Resolve(
        IReadOnlyDictionary<string, FileSystemRoot> configured, IReadOnlyList<string>? narrowed, out IReadOnlyList<string> problems)
    {
        var issues = new List<string>();
        if (configured.Count > 0)
        {
            problems = issues;
            return configured;
        }
        if (narrowed is not null)
        {
            var roots = new Dictionary<string, FileSystemRoot>(StringComparer.Ordinal);
            for (var index = 0; index < narrowed.Count; index++)
            {
                var directory = narrowed[index];
                if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
                {
                    issues.Add($"BrowseRoots:{index} must be an existing absolute directory.");
                    continue;
                }
                roots[$"computer-{index}"] = new FileSystemRoot(Path.GetFullPath(directory), ExcludedPaths: ExclusionsFor(Path.GetFullPath(directory)));
            }
            problems = issues;
            return roots;
        }
        problems = issues;
        return WholeComputer();
    }

    public static IReadOnlyDictionary<string, FileSystemRoot> WholeComputer()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new Dictionary<string, FileSystemRoot>(StringComparer.Ordinal)
            {
                [LinuxRootReference] = new(Path.GetPathRoot(Path.GetFullPath("."))!, ExcludedPaths: LinuxExcluded())
            };
        }
        var roots = new Dictionary<string, FileSystemRoot>(StringComparer.Ordinal);
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            var root = drive.RootDirectory.FullName;
            roots[char.ToLowerInvariant(root[0]).ToString()] = new FileSystemRoot(root, ExcludedPaths: ExclusionsFor(root));
        }
        return roots;
    }

    public static bool IsForbiddenTarget(string fullPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var windows = WindowsExcluded();
            return windows.Any(pattern => MatchesWildcard(fullPath, pattern, StringComparison.OrdinalIgnoreCase));
        }
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        foreach (var prefix in new[] { "/etc/backup-platform-agent", "/opt/backup-platform-agent", "/var/lib/backup-platform-agent" })
        {
            if (!candidate.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (candidate.Length == prefix.Length || candidate[prefix.Length] is '/' or '-')
            {
                var tail = candidate[prefix.Length..];
                if (tail.StartsWith("-", StringComparison.Ordinal))
                {
                    var slash = tail.IndexOf('/');
                    if (slash >= 0) tail = tail[slash..];
                }
                if (tail.StartsWith("/restored", StringComparison.Ordinal) || tail.StartsWith("/storage", StringComparison.Ordinal)) continue;
                return true;
            }
        }
        return false;
    }

    private static IReadOnlyList<string> ExclusionsFor(string root)
    {
        if (!OperatingSystem.IsWindows()) return LinuxExcluded();
        var drive = Path.GetPathRoot(root) ?? root;
        return new string[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(drive, "$Recycle.Bin"),
            Path.Combine(drive, "System Volume Information"),
            Path.Combine(drive, "Recovery"),
            Path.Combine(drive, "pagefile.sys"),
            Path.Combine(drive, "hiberfil.sys"),
            Path.Combine(drive, "swapfile.sys")
        }.Concat(WindowsExcluded()).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
    }

    internal static bool MatchesWildcard(string candidate, string pattern, StringComparison comparison)
    {
        var prefix = pattern.EndsWith('*') ? pattern[..^1] : pattern;
        return pattern.EndsWith('*')
            ? candidate.StartsWith(prefix, comparison)
            : candidate.Equals(pattern, comparison) || candidate.StartsWith(prefix + Path.DirectorySeparatorChar, comparison);
    }
}
