namespace BackupPlatform.StorageProviders.Central;

public static class StorageRootPath
{
    public static string Canonicalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (root is null) return Path.TrimEndingDirectorySeparator(full);
        var resolved = root;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, segment);
            if (Directory.Exists(resolved))
                resolved = new DirectoryInfo(resolved).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? resolved;
        }
        return Path.TrimEndingDirectorySeparator(resolved);
    }

    public static bool IsSameOrUnder(string path, string directory)
    {
        var prefix = directory.Length > 1 ? directory.TrimEnd('/') : directory;
        if (path == prefix) return true;
        return path.StartsWith(prefix.Length == 1 ? prefix : prefix + "/", StringComparison.Ordinal);
    }

    public static bool Overlaps(string first, string second) =>
        IsSameOrUnder(first, second) || IsSameOrUnder(second, first);
}
