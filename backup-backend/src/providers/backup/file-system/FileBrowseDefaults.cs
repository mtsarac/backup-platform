using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.BackupProviders.FileSystem;

public static class FileBrowseDefaults
{
    public const string LinuxRootReference = "computer";

    public static IReadOnlyList<string> LinuxExcluded(string? procSwaps = null)
    {
        var entries = new List<string>
        {
            "/proc", "/sys", "/dev", "/run", "/tmp", "/var/tmp", "/lost+found",
            "/etc/backup-platform-agent*", "/opt/backup-platform-agent*", "/var/lib/backup-platform-agent*"
        };
        var diskFolder = Environment.GetEnvironmentVariable("Agent__Backup__DiskFolder");
        if (!string.IsNullOrWhiteSpace(diskFolder)) entries.Add(diskFolder);
        foreach (var line in (procSwaps ?? TryReadProcSwaps()).Split('\n').Skip(1))
        {
            var name = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (name?.StartsWith('/') == true) entries.Add(name);
        }
        return entries;
    }

    private static string TryReadProcSwaps()
    {
        try { return OperatingSystem.IsLinux() ? File.ReadAllText("/proc/swaps") : ""; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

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


    public static IReadOnlyDictionary<string, FileSystemRoot> Resolve(
        IReadOnlyDictionary<string, FileSystemRoot> configured, IReadOnlyList<string>? narrowed, out IReadOnlyList<string> problems)
    {
        var issues = new List<string>();
        if (configured.Count > 0)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var merged = new Dictionary<string, FileSystemRoot>(StringComparer.Ordinal);
            foreach (var pair in configured)
            {
                var exclusions = (pair.Value.ExcludedPaths ?? [])
                    .Concat(ExclusionsFor(pair.Value.RootDirectory))
                    .Distinct(comparison)
                    .ToArray();
                merged[pair.Key] = pair.Value with { ExcludedPaths = exclusions };
            }
            problems = issues;
            return merged;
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

}
