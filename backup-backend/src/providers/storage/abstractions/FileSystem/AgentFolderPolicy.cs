namespace BackupPlatform.StorageProviders.Abstractions.FileSystem;

public static class AgentFolderPolicy
{
    private static readonly string[] LinuxPrefixes =
    [
        "/etc/backup-platform-agent", "/opt/backup-platform-agent", "/var/lib/backup-platform-agent"
    ];

    private static readonly string[] WindowsPrefixes =
    [
        "BackupAgent", "BackupAgentData"
    ];

    public static bool IsForbidden(string fullPath)
    {
        var candidate = ResolveRealPath(fullPath);
        if (OperatingSystem.IsWindows())
        {
            var parts = candidate.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < parts.Length; index++)
            {
                if (!WindowsPrefixes.Any(prefix => parts[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                if (parts[index].StartsWith("BackupAgentData", StringComparison.OrdinalIgnoreCase) && index + 1 < parts.Length
                    && parts[index + 1].Equals("storage", StringComparison.OrdinalIgnoreCase)) continue;
                return true;
            }
            return false;
        }
        foreach (var raw in LinuxPrefixes)
        {
            var prefix = ResolvePrefix(raw);
            if (!candidate.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (candidate.Length == prefix.Length || candidate[prefix.Length] is '/' or '-')
            {
                var tail = candidate[prefix.Length..];
                if (tail.StartsWith("-", StringComparison.Ordinal))
                {
                    var slash = tail.IndexOf('/');
                    tail = slash >= 0 ? tail[slash..] : "";
                }
                if (tail.StartsWith("/storage", StringComparison.Ordinal)) continue;
                return true;
            }
        }
        return false;
    }
    internal static string ResolvePrefix(string path)
    {
        var parent = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(parent) ? path : Path.Combine(ResolveRealPath(parent), Path.GetFileName(path));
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
