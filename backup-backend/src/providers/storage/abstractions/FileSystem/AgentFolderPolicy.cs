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

    public static bool IsForbiddenTarget(string fullPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var parts = Path.GetFullPath(fullPath).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < parts.Length; index++)
            {
                if (!WindowsAgentPrefixes.Any(prefix => parts[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                if (parts[index].StartsWith("BackupAgentData", StringComparison.OrdinalIgnoreCase) && index + 1 < parts.Length
                    && (parts[index + 1].Equals("restored", StringComparison.OrdinalIgnoreCase) || parts[index + 1].Equals("storage", StringComparison.OrdinalIgnoreCase)))
                    continue;
                return true;
            }
            return false;
        }
        var resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        foreach (var prefix in LinuxAgentPrefixes)
        {
            if (!resolved.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (resolved.Length == prefix.Length || resolved[prefix.Length] is '/' or '-')
            {
                var tail = resolved[prefix.Length..];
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
}
