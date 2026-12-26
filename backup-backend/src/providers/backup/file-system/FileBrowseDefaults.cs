
namespace BackupPlatform.BackupProviders.FileSystem;

public static class FileBrowseDefaults
{
    public const string LinuxRootReference = "computer";

    private static readonly string[] LinuxExcluded =
    [
        "/proc", "/sys", "/dev", "/run", "/tmp", "/var/tmp", "/lost+found", "/etc", "/root"
    ];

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
                [LinuxRootReference] = new(Path.GetPathRoot(Path.GetFullPath("."))!, ExcludedPaths: LinuxExcluded)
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
        if (!OperatingSystem.IsWindows()) return LinuxExcluded;
        var drive = Path.GetPathRoot(root) ?? root;
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new string[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Path.Combine(drive, "$Recycle.Bin"),
            Path.Combine(drive, "System Volume Information"),
            Path.Combine(drive, "Recovery"),
            Path.Combine(drive, "pagefile.sys"),
            Path.Combine(drive, "hiberfil.sys"),
            Path.Combine(drive, "swapfile.sys"),
            Path.Combine(programData, "BackupAgent"),
            Path.Combine(programData, "BackupAgent.updates"),
            Path.Combine(programData, "BackupAgentData", "staging"),
            Path.Combine(programData, "BackupAgentData", ".bp-vss"),
            Path.Combine(programFiles, "BackupAgent")
        }.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
    }
}
