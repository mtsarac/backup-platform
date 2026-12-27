namespace BackupPlatform.StorageProviders.Abstractions.FileSystem;

public static class AgentFolderPolicy
{
    public static IReadOnlyList<string> LinuxAgentPrefixes { get; } =
    [
        "/etc/backup-platform-agent", "/opt/backup-platform-agent", "/var/lib/backup-platform-agent"
    ];

    public static IReadOnlyList<string> WindowsAgentPrefixes { get; } =
    [
        "BackupAgent", "BackupAgentData"
    ];

    public static bool IsForbiddenTarget(string fullPath) =>
        IsForbidden(fullPath, allowRestored: true, allowStorage: true);

    public static bool IsForbiddenRestoreTarget(string fullPath) =>
        IsForbidden(fullPath, allowRestored: true, allowStorage: false);

    public static bool IsForbiddenDiskTarget(string fullPath) =>
        IsForbidden(fullPath, allowRestored: false, allowStorage: true);

    private static bool IsForbidden(string fullPath, bool allowRestored, bool allowStorage)
    {
        var candidatePath = ResolveRealPath(fullPath);
        if (OperatingSystem.IsWindows())
        {
            var parts = candidatePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < parts.Length; index++)
            {
                if (!WindowsAgentPrefixes.Any(prefix => parts[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                if (parts[index].StartsWith("BackupAgentData", StringComparison.OrdinalIgnoreCase) && index + 1 < parts.Length)
                {
                    if (allowRestored && parts[index + 1].Equals("restored", StringComparison.OrdinalIgnoreCase)) continue;
                    if (allowStorage && parts[index + 1].Equals("storage", StringComparison.OrdinalIgnoreCase)) continue;
                }
                return true;
            }
            return false;
        }
        foreach (var prefix in LinuxAgentPrefixes)
        {
            if (!candidatePath.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (candidatePath.Length == prefix.Length || candidatePath[prefix.Length] is '/' or '-')
            {
                var tail = candidatePath[prefix.Length..];
                if (tail.StartsWith("-", StringComparison.Ordinal))
                {
                    var slash = tail.IndexOf('/');
                    tail = slash >= 0 ? tail[slash..] : "";
                }
                if (allowRestored && tail.StartsWith("/restored", StringComparison.Ordinal)) continue;
                if (allowStorage && tail.StartsWith("/storage", StringComparison.Ordinal)) continue;
                return true;
            }
        }
        return false;
    }

    private static string ResolveRealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            current = info.Exists ? info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next : next;
        }
        return Path.TrimEndingDirectorySeparator(current);
    }
}
