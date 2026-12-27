using BackupPlatform.Contracts.Files;

namespace BackupPlatform.BackupProviders.FileSystem;

public sealed record FileSourceRootInfo(
    string Reference,
    string DisplayName,
    bool IsAvailable,
    string FullPath,
    bool CanWrite,
    long? TotalBytes = null,
    long? FreeBytes = null);

public sealed record FileSourceEntryInfo(string Name, string RelativePath, bool IsDirectory, bool IsSymbolicLink, long? SizeBytes, bool CanWrite);

public sealed record FileSourceListing(string Reference, string RelativePath, IReadOnlyList<FileSourceEntryInfo> Entries, bool Truncated);

public sealed class FileSourceBrowser(IReadOnlyDictionary<string, FileSystemRoot> roots)
{
    public const int MaximumEntriesPerDirectory = 1000;
    public const string FailureCodeDataKey = "file_browse_failure_code";
    private const string SourceGoneCode = "source_gone";
    private const string FolderGoneCode = "folder_gone";

    private static StringComparison NameComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public IReadOnlyList<FileSourceRootInfo> Roots => roots
        .Select(pair =>
        {
            var available = IsUsableRoot(pair.Value.RootDirectory);
            var (totalBytes, freeBytes) = available ? DriveSpaceOf(pair.Value.RootDirectory) : (null, null);
            return new FileSourceRootInfo(
                pair.Key,
                DisplayNameOf(pair.Value.RootDirectory),
                available,
                pair.Value.RootDirectory,
                new FileSourcePolicy(pair.Value.ExcludedPaths).CanWriteDirectory(pair.Value.RootDirectory),
                totalBytes,
                freeBytes);
        })
        .ToArray();

    public FileSourceEntryInfo CreateDirectory(string reference, string relativePath, string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!roots.TryGetValue(reference, out var root) || !IsUsableRoot(root.RootDirectory))
            throw Coded(new ArgumentException("Unknown or unavailable file source.", nameof(reference)), SourceGoneCode);
        if (!IsValidDirectoryName(name))
            throw new ArgumentException("Invalid directory name.", nameof(name));
        var normalized = Normalize(relativePath);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.RootDirectory));
        var policy = new FileSourcePolicy(root.ExcludedPaths);
        policy.EnsureVerified();
        var parentDirectory = CheckedDirectory(fullRoot, normalized, policy);
        var target = Path.Combine(parentDirectory, name);
        if (!policy.CanCreateDirectory(target))
            throw new ArgumentException("The path is excluded from the file source.", nameof(name));
        if (Directory.Exists(target) || File.Exists(target))
            throw new InvalidOperationException("The directory already exists.");
        try { Directory.CreateDirectory(target); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(target) || File.Exists(target))
                throw new InvalidOperationException("The directory already exists.", error);
            throw;
        }
        var relative = normalized.Length == 0 ? name : normalized + "/" + name;
        return new FileSourceEntryInfo(name, relative, true, false, null, policy.CanWriteDirectory(target));
    }

    public FileSourceListing List(string reference, string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!roots.TryGetValue(reference, out var root) || !IsUsableRoot(root.RootDirectory))
            throw Coded(new ArgumentException("Unknown or unavailable file source.", nameof(reference)), SourceGoneCode);
        var normalized = Normalize(relativePath);
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.RootDirectory));
        return FileSourcePolicy.WithBackupPrivilegeAsync(() =>
        {
            var policy = new FileSourcePolicy(root.ExcludedPaths);
            policy.EnsureVerified();
            var directory = CheckedDirectory(fullRoot, normalized, policy);
            var entries = new List<FileSourceEntryInfo>();
            var truncated = false;
            foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entries.Count >= MaximumEntriesPerDirectory) { truncated = true; break; }
                if (!policy.CanShow(item.FullName)) continue;
                var relative = normalized.Length == 0 ? item.Name : normalized + "/" + item.Name;
                var isDirectory = (item.Attributes & FileAttributes.Directory) != 0;
                var isLink = (item.Attributes & FileAttributes.ReparsePoint) != 0;
                long? size = null;
                if (!isDirectory && !isLink)
                {
                    try { size = new FileInfo(item.FullName).Length; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { size = null; }
                }
                entries.Add(new(item.Name, relative, isDirectory, isLink, size, isDirectory && !isLink && policy.CanWriteDirectory(item.FullName)));
            }
            entries.Sort((a, b) =>
            {
                var byKind = b.IsDirectory.CompareTo(a.IsDirectory);
                return byKind != 0 ? byKind : string.Compare(a.Name, b.Name, NameComparison);
            });
            return Task.FromResult(new FileSourceListing(reference, normalized, entries, truncated));
        }).GetAwaiter().GetResult();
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

    private static (long? TotalBytes, long? FreeBytes) DriveSpaceOf(string rootDirectory) =>
        DriveSpaceOf(rootDirectory, DriveInfo.GetDrives());

    public static (long? TotalBytes, long? FreeBytes) DriveSpaceOf(string rootDirectory, IEnumerable<DriveInfo> drives)
    {
        try
        {
            var best = MatchDrive(RealPath(rootDirectory), drives);
            return best is not null && best.IsReady ? (best.TotalSize, best.AvailableFreeSpace) : (null, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, null);
        }
    }

    public static DriveInfo? MatchDrive(string fullPath, IEnumerable<DriveInfo> drives)
    {
        DriveInfo? best = null;
        var bestLength = -1;
        foreach (var drive in drives)
        {
            var mount = Path.TrimEndingDirectorySeparator(drive.RootDirectory.FullName);
            var prefix = Path.EndsInDirectorySeparator(drive.RootDirectory.FullName)
                ? drive.RootDirectory.FullName
                : drive.RootDirectory.FullName + Path.DirectorySeparatorChar;
            if (!fullPath.Equals(mount, NameComparison) && !fullPath.StartsWith(prefix, NameComparison)) continue;
            if (drive.RootDirectory.FullName.Length <= bestLength) continue;
            best = drive;
            bestLength = drive.RootDirectory.FullName.Length;
        }
        return best;
    }

    private static bool IsValidDirectoryName(string? name) =>
        FileBrowsePaths.IsValidDirectoryName(name, OperatingSystem.IsWindows());

    private static ArgumentException Coded(ArgumentException exception, string code)
    {
        exception.Data[FailureCodeDataKey] = code;
        return exception;
    }

    public static bool PathAllowed(IReadOnlyDictionary<string, FileSystemRoot>? roots, string fullPath) =>
        ResolveAllowed(roots, fullPath) is not null;

    public static bool DiskPathAllowed(IReadOnlyDictionary<string, FileSystemRoot>? roots, string fullPath, string? readyStorageDirectory = null) =>
        ResolveAllowedDiskPath(roots, fullPath, readyStorageDirectory) is not null;

    public static string? ResolveAllowed(IReadOnlyDictionary<string, FileSystemRoot>? roots, string fullPath)
    {
        if (roots is null) return null;
        var candidate = RealPath(fullPath);
        foreach (var root in roots.Values)
        {
            if (string.IsNullOrWhiteSpace(root.RootDirectory)) continue;
            var basePath = RealPath(root.RootDirectory);
            if (!IsUnder(candidate, basePath)) continue;
            var policy = new FileSourcePolicy(root.ExcludedPaths);
            if (policy.CanCreateDirectory(candidate)) return candidate;
        }
        return null;
    }

    public static string? ResolveAllowedDiskPath(IReadOnlyDictionary<string, FileSystemRoot>? roots, string fullPath, string? readyStorageDirectory = null)
    {
        var candidate = RealPath(fullPath);
        if (!string.IsNullOrWhiteSpace(readyStorageDirectory))
        {
            var ready = RealPath(readyStorageDirectory);
            if (IsUnder(candidate, ready) && new FileSourcePolicy(null).CanUseAsOwnDisk(candidate, readyStorageDirectory))
                return candidate;
        }
        if (roots is null) return null;
        foreach (var root in roots.Values)
        {
            if (string.IsNullOrWhiteSpace(root.RootDirectory)) continue;
            var basePath = RealPath(root.RootDirectory);
            if (!IsUnder(candidate, basePath)) continue;
            if (new FileSourcePolicy(root.ExcludedPaths).CanUseAsOwnDisk(candidate, readyStorageDirectory)) return candidate;
        }
        return null;
    }

    private static bool IsUnder(string candidate, string root) =>
        candidate.Equals(root, NameComparison) || (!OperatingSystem.IsWindows() && root == "/")
        || candidate.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, NameComparison);

    public static string RealPath(string path)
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

    private static string CheckedDirectory(string root, string relative, FileSourcePolicy policy)
    {
        var result = root;
        if (relative.Length == 0) return result;
        foreach (var part in relative.Split('/'))
        {
            result = Path.Combine(result, part);
            if (!policy.CanShow(result))
                throw new ArgumentException("The path is excluded from the file source.", nameof(relative));
            if (!Directory.Exists(result))
                throw Coded(new ArgumentException("The directory does not exist inside the file source.", nameof(relative)), FolderGoneCode);
            if ((File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("A symbolic link or reparse point cannot be entered.", nameof(relative));
        }
        return result;
    }

    private static string Normalize(string path)
    {
        if (path is "" or ".") return "";
        if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) || Path.IsPathRooted(path)
            || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new ArgumentException("A confined relative path is required.", nameof(path));
        return path;
    }
}
