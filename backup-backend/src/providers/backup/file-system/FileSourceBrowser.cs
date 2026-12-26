namespace BackupPlatform.BackupProviders.FileSystem;

public sealed record FileSourceRootInfo(string Reference, string DisplayName, bool IsAvailable, string FullPath, bool CanWrite);

public sealed record FileSourceEntryInfo(string Name, string RelativePath, bool IsDirectory, bool IsSymbolicLink, long? SizeBytes, bool CanWrite);

public sealed record FileSourceListing(string Reference, string RelativePath, IReadOnlyList<FileSourceEntryInfo> Entries, bool Truncated);

public sealed class FileSourceBrowser(IReadOnlyDictionary<string, FileSystemRoot> roots)
{
    public const int MaximumEntriesPerDirectory = 1000;

    private static StringComparison NameComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public IReadOnlyList<FileSourceRootInfo> Roots => roots
        .Select(pair => new FileSourceRootInfo(pair.Key, DisplayNameOf(pair.Value.RootDirectory), IsUsableRoot(pair.Value.RootDirectory), pair.Value.RootDirectory, CanWriteDirectory(pair.Value.RootDirectory)))
        .ToArray();

    public FileSourceListing List(string reference, string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!roots.TryGetValue(reference, out var root) || !IsUsableRoot(root.RootDirectory))
            throw new ArgumentException("Unknown or unavailable file source.", nameof(reference));
        var normalized = Normalize(relativePath);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.RootDirectory));
        var directory = CheckedDirectory(fullRoot, normalized, root.ExcludedPaths);
        var entries = new List<FileSourceEntryInfo>();
        var truncated = false;
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= MaximumEntriesPerDirectory) { truncated = true; break; }
            if (IsExcluded(root.ExcludedPaths, item.FullName)) continue;
            var relative = normalized.Length == 0 ? item.Name : normalized + "/" + item.Name;
            var isDirectory = (item.Attributes & FileAttributes.Directory) != 0;
            var isLink = (item.Attributes & FileAttributes.ReparsePoint) != 0;
            long? size = null;
            if (!isDirectory && !isLink)
            {
                try { size = new FileInfo(item.FullName).Length; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { size = null; }
            }
            entries.Add(new(item.Name, relative, isDirectory, isLink, size, isDirectory && !isLink && CanWriteDirectory(item.FullName)));
        }
        entries.Sort((a, b) =>
        {
            var byKind = b.IsDirectory.CompareTo(a.IsDirectory);
            return byKind != 0 ? byKind : string.Compare(a.Name, b.Name, NameComparison);
        });
        return new(reference, normalized, entries, truncated);
    }

    private static string DisplayNameOf(string? rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory)) return "";
        var trimmed = Path.TrimEndingDirectorySeparator(rootDirectory);
        var name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed == Path.GetPathRoot(trimmed) ? "Computer" : trimmed;
    }

    private static bool IsUsableRoot(string? rootDirectory)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(rootDirectory) && Path.IsPathFullyQualified(rootDirectory)
                && Directory.Exists(rootDirectory)
                && (File.GetAttributes(rootDirectory) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static bool PathAllowed(IReadOnlyDictionary<string, FileSystemRoot>? roots, string fullPath) =>
        ResolveAllowed(roots, fullPath) is not null;

    public static string? ResolveAllowed(IReadOnlyDictionary<string, FileSystemRoot>? roots, string fullPath)
    {
        if (roots is null) return null;
        var candidate = RealPath(fullPath);
        foreach (var root in roots.Values)
        {
            if (string.IsNullOrWhiteSpace(root.RootDirectory)) continue;
            var basePath = RealPath(root.RootDirectory);
            if (!IsUnder(candidate, basePath)) continue;
            var excluded = root.ExcludedPaths?.Select(RealPath).ToArray();
            if (!IsExcluded(excluded, candidate)) return candidate;
        }
        return null;
    }

    private static bool IsUnder(string candidate, string root) =>
        candidate.Equals(root, NameComparison) || root == Path.GetPathRoot(root)
        || candidate.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, NameComparison);

    internal static string RealPath(string path)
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

    private static string CheckedDirectory(string root, string relative, IReadOnlyList<string>? excluded)
    {
        var result = root;
        if (relative.Length == 0) return result;
        foreach (var part in relative.Split('/'))
        {
            result = Path.Combine(result, part);
            if (IsExcluded(excluded, result))
                throw new ArgumentException("The path is excluded from the file source.", nameof(relative));
            if ((File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("A symbolic link or reparse point cannot be entered.", nameof(relative));
        }
        if (!Directory.Exists(result))
            throw new ArgumentException("The directory does not exist inside the file source.", nameof(relative));
        return result;
    }

    private static bool IsExcluded(IReadOnlyList<string>? excluded, string fullPath)
    {
        if (excluded is not { Count: > 0 }) return false;
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        foreach (var entry in excluded)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            var blocked = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry));
            if (candidate.Equals(blocked, NameComparison)) return true;
            if (candidate.StartsWith(blocked + Path.DirectorySeparatorChar, NameComparison)) return true;
        }
        return false;
    }

    private static string Normalize(string path)
    {
        if (path is "" or ".") return "";
        if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) || Path.IsPathRooted(path)
            || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new ArgumentException("A confined relative path is required.", nameof(path));
        return path;
    }
    private static bool CanWriteDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return false;
        if (OperatingSystem.IsWindows()) return (File.GetAttributes(directory) & FileAttributes.ReadOnly) == 0;
        return access(directory, 2) == 0;
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int access(string pathname, int mode);
}
