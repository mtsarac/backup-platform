using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.BackupProviders.FileSystem;

public sealed class FileSourcePolicy(IReadOnlyList<string>? excluded)
{
    private readonly string[] _blockedPaths = (excluded ?? [])
        .Where(entry => !string.IsNullOrWhiteSpace(entry) && !entry.EndsWith('*'))
        .Select(entry => Path.TrimEndingDirectorySeparator(OperatingSystem.IsWindows() ? Path.GetFullPath(entry) : FileSourceBrowser.RealPath(entry)))
        .ToArray();
    private readonly string[] _blockedPrefixes = (excluded ?? [])
        .Where(entry => !string.IsNullOrWhiteSpace(entry) && entry.EndsWith('*'))
        .Select(entry => entry[..^1])
        .ToArray();

    public static FileSourcePolicy For(FileSystemRoot root) => new(root.ExcludedPaths);

    public bool IsAllowed(string fullPath) => !IsTextExcluded(fullPath);

    public bool IsAllowedRealPath(string path) => IsAllowed(FileSourceBrowser.RealPath(path));

    public bool CanUseAsOwnDisk(string fullPath, string? readyStorageDirectory = null)
    {
        var resolved = FileSourceBrowser.RealPath(fullPath);
        if (!string.IsNullOrWhiteSpace(readyStorageDirectory))
        {
            var ready = FileSourceBrowser.RealPath(readyStorageDirectory);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (resolved.Equals(ready, comparison) || resolved.StartsWith(ready + Path.DirectorySeparatorChar, comparison)) return true;
        }
        return IsAllowed(resolved) && !AgentFolderPolicy.IsForbidden(resolved);
    }

    public bool IsTextExcluded(string fullPath)
    {
        var candidate = fullPath;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var blocked in _blockedPaths)
            if (candidate.Equals(blocked, comparison) || candidate.StartsWith(blocked + Path.DirectorySeparatorChar, comparison))
                return true;
        foreach (var prefix in _blockedPrefixes)
            if (candidate.StartsWith(prefix, comparison)) return true;
        return false;
    }
}
