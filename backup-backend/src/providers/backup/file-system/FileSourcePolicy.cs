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
        .Select(entry => ResolvePrefix(entry[..^1]))
        .ToArray();

    internal static string ResolvePrefix(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var parent = Path.GetDirectoryName(trimmed);
        return string.IsNullOrEmpty(parent) ? trimmed : Path.Combine(FileSourceBrowser.RealPath(parent), Path.GetFileName(trimmed));
    }


    public bool IsAllowed(string fullPath) => !IsTextExcluded(fullPath);

    public bool IsAllowedRealPath(string path) => IsAllowed(FileSourceBrowser.RealPath(path));

    public bool CanUseAsOwnDisk(string fullPath, string? readyStorageDirectory = null, string? diskFolder = null)
    {
        var resolved = FileSourceBrowser.RealPath(fullPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var allowed in new[] { readyStorageDirectory, diskFolder })
        {
            if (string.IsNullOrWhiteSpace(allowed)) continue;
            var ready = FileSourceBrowser.RealPath(allowed);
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
