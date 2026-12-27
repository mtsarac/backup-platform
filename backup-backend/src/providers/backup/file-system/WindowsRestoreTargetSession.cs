using BackupPlatform.BackupProviders.Abstractions;

namespace BackupPlatform.BackupProviders.FileSystem;

internal sealed class WindowsRestoreTargetSession : IRestoreTargetSession
{
    private const string InternalRestorePrefix = ".bp-restore-";
    private const UnixFileMode SafeModes = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
    private static StringComparer Paths => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;
    private readonly IWindowsFilePermissions? _windowsPermissions;
    private readonly Func<string, IReadOnlyList<string>, int, string> _chooseStagingBase;
    private readonly Dictionary<string, string> _stagingByVolume = new(Paths);
    private readonly Dictionary<string, string> _stagedFiles = new(Paths);
    private readonly Dictionary<string, string> _backups = new(Paths);
    private int _stageCounter;
    private int _backupCounter;

    public WindowsRestoreTargetSession(RestoreTargetSessionOptions options, Func<string, IReadOnlyList<string>, int, string> chooseStagingBase)
    {
        var baseRoot = ExistingRoot(options.TargetDirectory);
        _root = CheckedPath(baseRoot, Normalize(options.RelativeDirectory, allowRoot: true));
        if (!OperatingSystem.IsWindows() && FileBrowseDefaults.IsForbiddenTarget(FileSourceBrowser.RealPath(_root)))
            throw new FileAccessFailureException(FileFailureKind.AccessDenied, null, "The agent's own folders cannot be used as a restore target.");
        _windowsPermissions = options.WindowsPermissions;
        _chooseStagingBase = chooseStagingBase;
    }

    public void CheckTarget(string relativePath, bool isDirectory, bool isSymlink, bool overwrite)
    {
        var target = CheckedPath(_root, relativePath);
        if (!OperatingSystem.IsWindows() && FileBrowseDefaults.IsForbiddenTarget(FileSourceBrowser.RealPath(target)))
            throw new FileAccessFailureException(FileFailureKind.AccessDenied, relativePath, "The agent's own folders cannot be used as a restore target.");
        if (!isDirectory && Directory.Exists(target))
            throw new FileAccessFailureException(FileFailureKind.TargetExists, relativePath, "A restore file conflicts with a directory.");
        if (File.Exists(target) && (isDirectory || !overwrite))
            throw new FileAccessFailureException(FileFailureKind.TargetExists, relativePath, "An existing restore target cannot be overwritten.");
    }

    public FileStream OpenStageWrite(string relativeTargetPath, out string stagedToken)
    {
        var target = CheckedPath(_root, relativeTargetPath);
        var index = _stageCounter++;
        var stagedPath = Path.Combine(StagingFor(target, [target]), "file-" + index);
        stagedToken = "file-" + index;
        _stagedFiles[stagedToken] = stagedPath;
        return new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
    }

    public void FinalizeStagedFile(string stagedToken, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl)
    {
        var stagedPath = _stagedFiles[stagedToken];
        File.SetLastWriteTimeUtc(stagedPath, lastWriteTimeUtc.UtcDateTime);
        if (!OperatingSystem.IsWindows())
        {
            if (unixMode is { } mode) File.SetUnixFileMode(stagedPath, mode & SafeModes);
            if (windowsAccessControl is { } descriptor) _windowsPermissions!.ApplyAccessControl(stagedPath, false, descriptor);
        }
    }

    public void EnsureDirectories(string relativeDirectory, IList<string> createdDirectories)
    {
        var prefix = "";
        foreach (var part in Normalize(relativeDirectory).Split('/'))
        {
            prefix = prefix.Length == 0 ? part : prefix + "/" + part;
            var path = CheckedPath(_root, prefix);
            if (Directory.Exists(path)) continue;
            CreatePrivateDirectory(path);
            createdDirectories.Add(prefix);
        }
    }

    public void InstallFile(string stagedToken, string relativeTargetPath, bool overwrite, DateTimeOffset lastWriteTimeUtc,
        UnixFileMode? unixMode, string? windowsAccessControl, out string? backupToken)
    {
        var target = CheckedPath(_root, relativeTargetPath);
        backupToken = BackupIfExists(target, overwrite, relativeTargetPath);
        File.Move(_stagedFiles[stagedToken], target);
        if (OperatingSystem.IsWindows())
        {
            File.SetLastWriteTimeUtc(target, lastWriteTimeUtc.UtcDateTime);
            if (windowsAccessControl is { } descriptor) _windowsPermissions!.ApplyAccessControl(target, false, descriptor);
        }
    }

    public void InstallSymbolicLink(string relativeTargetPath, string linkTarget, bool isDirectory, bool overwrite, out string? backupToken)
    {
        var target = CheckedPath(_root, relativeTargetPath);
        backupToken = BackupIfExists(target, overwrite, relativeTargetPath);
        if (isDirectory) Directory.CreateSymbolicLink(target, linkTarget);
        else File.CreateSymbolicLink(target, linkTarget);
    }

    public void SetDirectoryMetadata(string relativePath, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl)
    {
        var target = CheckedPath(_root, relativePath);
        Directory.SetLastWriteTimeUtc(target, lastWriteTimeUtc.UtcDateTime);
        if (!OperatingSystem.IsWindows() && unixMode is { } mode) File.SetUnixFileMode(target, mode & SafeModes);
        if (windowsAccessControl is { } descriptor) _windowsPermissions!.ApplyAccessControl(target, true, descriptor);
    }

    public void Rollback(IReadOnlyList<RestoreAppliedEntry> applied, IReadOnlyList<string> createdDirectories)
    {
        var errors = new List<Exception>();
        foreach (var relative in createdDirectories)
        {
            var directory = CheckedPath(_root, relative);
            try
            {
                if (_windowsPermissions is not null) _windowsPermissions.CreatePrivateDirectory(directory);
                else if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception error) { errors.Add(error); }
        }
        foreach (var item in applied.AsEnumerable().Reverse())
        {
            var target = CheckedPath(_root, item.RelativePath);
            try
            {
                if (item.Installed)
                {
                    if ((File.GetAttributes(target) & FileAttributes.Directory) != 0) Directory.Delete(target);
                    else File.Delete(target);
                }
                if (item.BackupToken is not null && _backups.TryGetValue(item.BackupToken, out var backupPath))
                    File.Move(backupPath, target);
            }
            catch (Exception error) { errors.Add(error); }
        }
        foreach (var relative in createdDirectories.AsEnumerable().Reverse())
        {
            try { Directory.Delete(CheckedPath(_root, relative)); }
            catch (Exception error) { errors.Add(error); }
        }
        if (errors.Count > 0) throw new AggregateException(errors);
    }

    public void CleanupStaging()
    {
        foreach (var directory in _stagingByVolume.Values) Directory.Delete(directory, recursive: true);
        _stagingByVolume.Clear();
    }

    public void Dispose()
    {
    }

    private string? BackupIfExists(string target, bool overwrite, string relativeTargetPath)
    {
        if (!File.Exists(target)) return null;
        if (!overwrite) throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore target was created concurrently.");
        var backupToken = "old-" + _backupCounter++;
        var backupPath = Path.Combine(StagingFor(target, [target]), backupToken);
        File.Move(target, backupPath);
        _backups[backupToken] = backupPath;
        return backupToken;
    }

    private string StagingFor(string targetPath, IReadOnlyList<string> candidates)
    {
        var volume = FileSystemBackupProvider.VolumeKey(targetPath);
        if (_stagingByVolume.TryGetValue(volume, out var existing)) return existing;
        var baseDirectory = _chooseStagingBase(volume, candidates, 100);
        var stagingDirectory = Path.Combine(baseDirectory, InternalRestorePrefix + Guid.NewGuid().ToString("N"));
        CreatePrivateDirectory(stagingDirectory);
        _stagingByVolume[volume] = stagingDirectory;
        return stagingDirectory;
    }

    private void CreatePrivateDirectory(string path)
    {
        if (_windowsPermissions is not null) _windowsPermissions.CreatePrivateDirectory(path);
        else if (!OperatingSystem.IsWindows()) Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else throw new InvalidOperationException("Windows file restores require the Windows permissions adapter.");
    }

    private static string ExistingRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("An existing absolute non-link directory is required.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static string Normalize(string path, bool allowRoot = false)
    {
        if (allowRoot && path is "" or ".") return "";
        if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) || Path.IsPathRooted(path)
            || path.Split('/').Any(segment => segment is "" or "." or "..")) throw new InvalidDataException("A confined relative path is required.");
        return path;
    }

    private static string CheckedPath(string root, string relative)
    {
        var result = root;
        if (relative.Length == 0) return result;
        foreach (var part in Normalize(relative).Split('/'))
        {
            result = Path.Combine(result, part);
            try
            {
                if ((File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A path contains a symbolic link or reparse point.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return result;
    }
}
