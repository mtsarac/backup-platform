using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using BackupPlatform.BackupProviders.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.BackupProviders.FileSystem;

[SupportedOSPlatform("linux")]
internal sealed class LinuxRestoreTargetSession : IRestoreTargetSession
{
    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
    private static readonly int NoFollow = Arm ? 0x8000 : 0x20000;
    private static readonly int DirectoryFlag = Arm ? 0x4000 : 0x10000;
    private static readonly int DirectoryFlags = DirectoryFlag | NoFollow | 0x80000;
    private static readonly int StageFileFlags = 1 | 0x40 | 0x80 | NoFollow | 0x80000;
    private const int AtSymlinkNoFollow = 0x100;
    private const int AtRemovedir = 0x200;
    private const int AtEmptyPath = 0x1000;
    private const int StatxMask = 0x1 | 0x2 | 0x8 | 0x40 | 0x100 | 0x200 | 0x1000;
    private const int DirectoryMode = 0x4000;
    private const uint RenameNoReplace = 1;
    private const long UtimeOmit = (1L << 30) - 2;
    private const UnixFileMode SafeModes = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private sealed record StagingEntry(SafeFileHandle ParentHandle, string FolderName, SafeFileHandle Handle, bool OwnsParent);
    private sealed record StagedItem(StagingEntry Staging, string Name);
    private readonly struct HandleLease(SafeFileHandle handle, bool owns) : IDisposable
    {
        public SafeFileHandle Handle { get; } = handle;
        public void Dispose() { if (owns) Handle.Dispose(); }
    }

    private readonly string _rootPath;
    private readonly SafeFileHandle _rootHandle;
    private readonly SafeFileHandle? _agentStagingBaseHandle;
    private readonly uint _effectiveUid;
    private readonly List<SafeFileHandle> _ownedHandles = [];
    private readonly Dictionary<(uint Major, uint Minor, ulong MountId), StagingEntry> _stagingByDevice = [];
    private readonly List<StagingEntry> _stagingEntries = [];
    private readonly Dictionary<string, StagedItem> _stagedFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StagedItem> _backups = new(StringComparer.Ordinal);
    private int _stageCounter;
    private int _backupCounter;

    public LinuxRestoreTargetSession(RestoreTargetSessionOptions options)
    {
        var baseRoot = ExistingNonLinkDirectory(options.TargetDirectory);
        var normalizedRelative = NormalizeRelative(options.RelativeDirectory, allowRoot: true);
        _rootPath = normalizedRelative.Length == 0 ? baseRoot : Path.Combine(baseRoot, normalizedRelative.Replace('/', Path.DirectorySeparatorChar));
        if (FileBrowseDefaults.IsForbiddenTarget(FileSourceBrowser.RealPath(_rootPath)))
            throw new FileAccessFailureException(FileFailureKind.AccessDenied, null, "The agent's own folders cannot be used as a restore target.");
        _effectiveUid = Unix.GetEuid();
        _rootHandle = OpenDirectoryPath(_rootPath);
        _ownedHandles.Add(_rootHandle);
        if (!string.IsNullOrWhiteSpace(options.AgentStagingDirectory) && Directory.Exists(options.AgentStagingDirectory))
        {
            try
            {
                var agentStagingHandle = OpenDirectoryPath(Path.GetFullPath(options.AgentStagingDirectory));
                _ownedHandles.Add(agentStagingHandle);
                _agentStagingBaseHandle = agentStagingHandle;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public void CheckTarget(string relativePath, bool isDirectory, bool isSymlink, bool overwrite)
    {
        var normalized = NormalizeRelative(relativePath, allowRoot: false);
        var fullTarget = Path.Combine(_rootPath, normalized.Replace('/', Path.DirectorySeparatorChar));
        if (FileBrowseDefaults.IsForbiddenTarget(fullTarget))
            throw new FileAccessFailureException(FileFailureKind.AccessDenied, normalized, "The agent's own folders cannot be used as a restore target.");
        var segments = normalized.Split('/');
        SafeFileHandle current = _rootHandle;
        var ownedCurrent = false;
        try
        {
            var prefix = "";
            for (var index = 0; index < segments.Length - 1; index++)
            {
                prefix = prefix.Length == 0 ? segments[index] : prefix + "/" + segments[index];
                if (FileBrowseDefaults.IsForbiddenTarget(Path.Combine(_rootPath, prefix.Replace('/', Path.DirectorySeparatorChar))))
                    throw new FileAccessFailureException(FileFailureKind.AccessDenied, normalized, "The agent's own folders cannot be used as a restore target.");
                var descriptor = Unix.OpenAt(current, segments[index], DirectoryFlags, 0);
                if (descriptor < 0)
                {
                    var err = Marshal.GetLastPInvokeError();
                    if (err == 2) return;
                    throw Unix.MapError(err);
                }
                var next = Unix.Wrap(descriptor);
                if (ownedCurrent) current.Dispose();
                current = next;
                ownedCurrent = true;
            }

            if (!TryStatAt(current, segments[^1], AtSymlinkNoFollow, out var status)) return;
            var existingIsDirectory = (status.Mode & 0xf000) == DirectoryMode;
            if (!isDirectory && existingIsDirectory)
                throw new FileAccessFailureException(FileFailureKind.TargetExists, normalized, "A restore file conflicts with a directory.");
            if (isDirectory && !existingIsDirectory)
                throw new FileAccessFailureException(FileFailureKind.TargetExists, normalized, "An existing restore target cannot be overwritten.");
            if (!isDirectory && !overwrite)
                throw new FileAccessFailureException(FileFailureKind.TargetExists, normalized, "An existing restore target cannot be overwritten.");
        }
        finally
        {
            if (ownedCurrent) current.Dispose();
        }
    }

    public FileStream OpenStageWrite(string relativeTargetPath, out string stagedToken)
    {
        var staging = StagingFor(relativeTargetPath);
        var name = "file-" + _stageCounter++;
        var descriptor = Unix.OpenAt(staging.Handle, name, StageFileFlags, 0x180);
        var handle = Unix.Wrap(descriptor);
        try
        {
            _stagedFiles[name] = new StagedItem(staging, name);
            stagedToken = name;
            return new FileStream(handle, FileAccess.ReadWrite, 64 * 1024, isAsync: false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public void FinalizeStagedFile(string stagedToken, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl)
    {
        var item = _stagedFiles[stagedToken];
        SetTimesAt(item.Staging.Handle, item.Name, lastWriteTimeUtc, AtSymlinkNoFollow);
        if (unixMode is { } mode)
            SetModeAt(item.Staging.Handle, item.Name, mode, AtSymlinkNoFollow);
    }

    public void EnsureDirectories(string relativeDirectory, IList<string> createdDirectories)
    {
        var normalized = NormalizeRelative(relativeDirectory, allowRoot: false);
        var segments = normalized.Split('/');
        SafeFileHandle current = _rootHandle;
        var ownedCurrent = false;
        try
        {
            var prefix = "";
            foreach (var segment in segments)
            {
                prefix = prefix.Length == 0 ? segment : prefix + "/" + segment;
                var full = Path.Combine(_rootPath, prefix.Replace('/', Path.DirectorySeparatorChar));
                if (FileBrowseDefaults.IsForbiddenTarget(full))
                    throw new FileAccessFailureException(FileFailureKind.AccessDenied, prefix, "The agent's own folders cannot be used as a restore target.");
                var descriptor = Unix.OpenAt(current, segment, DirectoryFlags, 0);
                if (descriptor < 0)
                {
                    var err = Marshal.GetLastPInvokeError();
                    if (err != 2) throw Unix.MapError(err);
                    if (Unix.MkDirAt(current, segment, 0x1C0) != 0)
                    {
                        var mkdirErr = Marshal.GetLastPInvokeError();
                        if (mkdirErr != 17) throw Unix.MapError(mkdirErr);
                    }
                    else
                    {
                        createdDirectories.Add(prefix);
                    }
                    descriptor = Unix.OpenAt(current, segment, DirectoryFlags, 0);
                }
                var next = Unix.Wrap(descriptor);
                if (ownedCurrent) current.Dispose();
                current = next;
                ownedCurrent = true;
            }
        }
        finally
        {
            if (ownedCurrent) current.Dispose();
        }
    }

    public void InstallFile(string stagedToken, string relativeTargetPath, bool overwrite, DateTimeOffset lastWriteTimeUtc,
        UnixFileMode? unixMode, string? windowsAccessControl, out string? backupToken)
    {
        var item = _stagedFiles[stagedToken];
        var (parentRelative, leafName) = SplitParentAndLeaf(relativeTargetPath);
        using var parentLease = OpenSubdirectoryHandle(parentRelative);
        var parent = parentLease.Handle;
        backupToken = BackupIfExists(parent, item.Staging, leafName, relativeTargetPath, overwrite);
        if (overwrite)
        {
            if (Unix.RenameAt(item.Staging.Handle, item.Name, parent, leafName) != 0)
                throw Unix.MapError(Marshal.GetLastPInvokeError());
            return;
        }

        try
        {
            if (Unix.RenameAt2(item.Staging.Handle, item.Name, parent, leafName, RenameNoReplace) == 0) return;
            var err = Marshal.GetLastPInvokeError();
            if (err is not (22 or 38 or 95))
            {
                if (err == 17) throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore target was created concurrently.");
                throw Unix.MapError(err);
            }
        }
        catch (EntryPointNotFoundException)
        {
        }

        if (Unix.LinkAt(item.Staging.Handle, item.Name, parent, leafName, 0) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == 17) throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore target was created concurrently.");
            throw Unix.MapError(err);
        }
        Unix.UnlinkAt(item.Staging.Handle, item.Name, 0);
    }

    public void InstallSymbolicLink(string relativeTargetPath, string linkTarget, bool isDirectory, bool overwrite, out string? backupToken)
    {
        var (parentRelative, leafName) = SplitParentAndLeaf(relativeTargetPath);
        using var parentLease = OpenSubdirectoryHandle(parentRelative);
        var parent = parentLease.Handle;
        StagingEntry? staging = null;
        if (TryStatAt(parent, leafName, AtSymlinkNoFollow, out _))
        {
            if (!overwrite)
                throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore target was created concurrently.");
            staging = StagingFor(relativeTargetPath);
        }
        backupToken = staging is null ? null : BackupIfExists(parent, staging, leafName, relativeTargetPath, overwrite);
        if (Unix.SymlinkAt(linkTarget, parent, leafName) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == 17) throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore target was created concurrently.");
            throw Unix.MapError(err);
        }
    }

    public void SetDirectoryMetadata(string relativePath, DateTimeOffset lastWriteTimeUtc, UnixFileMode? unixMode, string? windowsAccessControl)
    {
        using var lease = OpenSubdirectoryHandle(relativePath);
        SetTimesHandle(lease.Handle, lastWriteTimeUtc);
        if (unixMode is { } mode && Unix.Fchmod(lease.Handle, (uint)(mode & SafeModes)) != 0)
            throw Unix.MapError(Marshal.GetLastPInvokeError());
    }

    public void Rollback(IReadOnlyList<RestoreAppliedEntry> applied, IReadOnlyList<string> createdDirectories)
    {
        var errors = new List<Exception>();
        foreach (var directory in createdDirectories)
        {
            try
            {
                using var lease = OpenSubdirectoryHandle(directory);
                if (Unix.Fchmod(lease.Handle, 0x1C0) != 0)
                    throw Unix.MapError(Marshal.GetLastPInvokeError());
            }
            catch (Exception ex) { errors.Add(ex); }
        }

        for (var index = applied.Count - 1; index >= 0; index--)
        {
            var item = applied[index];
            try
            {
                var (parentRelative, leafName) = SplitParentAndLeaf(item.RelativePath);
                using var parentLease = OpenSubdirectoryHandle(parentRelative);
                var parent = parentLease.Handle;
                if (item.Installed)
                {
                    var flags = item.IsDirectory && !item.IsSymlink ? AtRemovedir : 0;
                    if (Unix.UnlinkAt(parent, leafName, flags) != 0)
                    {
                        var err = Marshal.GetLastPInvokeError();
                        if (err != 2) throw Unix.MapError(err);
                    }
                }
                if (item.BackupToken is not null && _backups.TryGetValue(item.BackupToken, out var backup))
                {
                    if (Unix.RenameAt(backup.Staging.Handle, backup.Name, parent, leafName) != 0)
                        throw Unix.MapError(Marshal.GetLastPInvokeError());
                }
            }
            catch (Exception ex) { errors.Add(ex); }
        }

        for (var index = createdDirectories.Count - 1; index >= 0; index--)
        {
            try
            {
                var (parentRelative, leafName) = SplitParentAndLeaf(createdDirectories[index]);
                using var parentLease = OpenSubdirectoryHandle(parentRelative);
                if (Unix.UnlinkAt(parentLease.Handle, leafName, AtRemovedir) != 0)
                {
                    var err = Marshal.GetLastPInvokeError();
                    if (err != 2) throw Unix.MapError(err);
                }
            }
            catch (Exception ex) { errors.Add(ex); }
        }

        if (errors.Count > 0) throw new AggregateException(errors);
    }

    public void CleanupStaging()
    {
        foreach (var entry in _stagingEntries)
        {
            ClearDirectoryContents(entry.Handle);
            Unix.UnlinkAt(entry.ParentHandle, entry.FolderName, AtRemovedir);
        }
        _stagingEntries.Clear();
        _stagingByDevice.Clear();
    }

    public void Dispose()
    {
        for (var index = _ownedHandles.Count - 1; index >= 0; index--)
            _ownedHandles[index].Dispose();
        _ownedHandles.Clear();
    }

    private string? BackupIfExists(SafeFileHandle parent, StagingEntry staging, string leafName, string relativeTargetPath, bool overwrite)
    {
        if (!TryStatAt(parent, leafName, AtSymlinkNoFollow, out var status)) return null;
        if (!overwrite)
            throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore target was created concurrently.");
        if ((status.Mode & 0xf000) == DirectoryMode)
            throw new FileAccessFailureException(FileFailureKind.TargetExists, relativeTargetPath, "A restore file conflicts with a directory.");
        var backupName = "old-" + _backupCounter++;
        if (Unix.RenameAt(parent, leafName, staging.Handle, backupName) != 0)
            throw Unix.MapError(Marshal.GetLastPInvokeError());
        _backups[backupName] = new StagedItem(staging, backupName);
        return backupName;
    }

    private StagingEntry StagingFor(string relativeTargetPath)
    {
        var normalized = NormalizeRelative(relativeTargetPath, allowRoot: false);
        var segments = normalized.Split('/');
        var chain = new List<(SafeFileHandle Handle, Unix.Statx Stat)>();
        var rootStat = StatHandle(_rootHandle);
        chain.Add((_rootHandle, rootStat));
        SafeFileHandle current = _rootHandle;
        for (var index = 0; index < segments.Length - 1; index++)
        {
            var descriptor = Unix.OpenAt(current, segments[index], DirectoryFlags, 0);
            if (descriptor < 0)
            {
                var err = Marshal.GetLastPInvokeError();
                if (err == 2) break;
                throw Unix.MapError(err);
            }
            var next = Unix.Wrap(descriptor);
            var stat = StatHandle(next);
            chain.Add((next, stat));
            current = next;
        }

        try
        {
            var targetStat = chain[^1].Stat;
            var device = (targetStat.DevMajor, targetStat.DevMinor, Unix.MountIdOf(targetStat));
            if (_stagingByDevice.TryGetValue(device, out var existing)) return existing;

            if (_agentStagingBaseHandle is not null)
            {
                var agentStat = StatHandle(_agentStagingBaseHandle);
                if ((agentStat.DevMajor, agentStat.DevMinor, Unix.MountIdOf(agentStat)) == device
                    && TryCreatePrivateStaging(_agentStagingBaseHandle, ownsParent: false, out var agentEntry))
                {
                    _stagingByDevice[device] = agentEntry!;
                    _stagingEntries.Add(agentEntry!);
                    return agentEntry!;
                }
            }

            for (var index = chain.Count - 1; index >= 0; index--)
            {
                var (candidate, stat) = chain[index];
                if ((stat.DevMajor, stat.DevMinor, Unix.MountIdOf(stat)) != device) break;
                if (TryCreatePrivateStaging(candidate, ownsParent: index > 0, out var entry))
                {
                    if (index > 0) _ownedHandles.Add(candidate);
                    _stagingByDevice[device] = entry!;
                    _stagingEntries.Add(entry!);
                    return entry!;
                }
            }

            throw new FileAccessFailureException(FileFailureKind.AccessDenied, null, "No writable restore staging folder was found on the target volume.");
        }
        finally
        {
            for (var index = chain.Count - 1; index >= 1; index--)
            {
                if (!_ownedHandles.Contains(chain[index].Handle))
                    chain[index].Handle.Dispose();
            }
        }
    }

    private bool TryCreatePrivateStaging(SafeFileHandle parent, bool ownsParent, out StagingEntry? entry)
    {
        var name = ".bp-restore-" + Guid.NewGuid().ToString("N");
        if (Unix.MkDirAt(parent, name, 0x1C0) != 0)
        {
            entry = null;
            return false;
        }
        var descriptor = Unix.OpenAt(parent, name, DirectoryFlags, 0);
        if (descriptor < 0)
        {
            Unix.UnlinkAt(parent, name, AtRemovedir);
            entry = null;
            return false;
        }
        var handle = Unix.Wrap(descriptor);
        var stat = StatHandle(handle);
        if ((stat.Mode & 0xf000) != DirectoryMode || stat.Uid != _effectiveUid || (stat.Mode & 0x1FF) != 0x1C0)
        {
            handle.Dispose();
            Unix.UnlinkAt(parent, name, AtRemovedir);
            throw new UnauthorizedAccessException("Restore staging directory failed ownership verification.");
        }
        _ownedHandles.Add(handle);
        entry = new StagingEntry(parent, name, handle, ownsParent);
        return true;
    }

    private HandleLease OpenSubdirectoryHandle(string relativePath)
    {
        if (relativePath.Length == 0)
            return new HandleLease(_rootHandle, owns: false);
        var normalized = NormalizeRelative(relativePath, allowRoot: false);
        var segments = normalized.Split('/');
        SafeFileHandle current = _rootHandle;
        var ownedCurrent = false;
        try
        {
            var prefix = "";
            foreach (var segment in segments)
            {
                prefix = prefix.Length == 0 ? segment : prefix + "/" + segment;
                if (FileBrowseDefaults.IsForbiddenTarget(Path.Combine(_rootPath, prefix.Replace('/', Path.DirectorySeparatorChar))))
                    throw new FileAccessFailureException(FileFailureKind.AccessDenied, prefix, "The agent's own folders cannot be used as a restore target.");
                var next = Unix.Wrap(Unix.OpenAt(current, segment, DirectoryFlags, 0));
                if (ownedCurrent) current.Dispose();
                current = next;
                ownedCurrent = true;
            }
            return new HandleLease(current, owns: true);
        }
        catch
        {
            if (ownedCurrent) current.Dispose();
            throw;
        }
    }

    private static (string ParentRelative, string LeafName) SplitParentAndLeaf(string relativePath)
    {
        var normalized = NormalizeRelative(relativePath, allowRoot: false);
        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? ("", normalized) : (normalized[..slash], normalized[(slash + 1)..]);
    }

    private static SafeFileHandle OpenDirectoryPath(string fullPath)
    {
        var current = Unix.Wrap(Unix.Open("/", DirectoryFlags, 0));
        try
        {
            foreach (var segment in Path.GetFullPath(fullPath).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Unix.Wrap(Unix.OpenAt(current, segment, DirectoryFlags, 0));
                current.Dispose();
                current = next;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private static string ExistingNonLinkDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("An existing absolute non-link directory is required.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static string NormalizeRelative(string path, bool allowRoot)
    {
        if (allowRoot && path is "" or ".") return "";
        if (string.IsNullOrEmpty(path) || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) || Path.IsPathRooted(path)
            || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException("A confined relative path is required.");
        return path;
    }

    private static Unix.Statx StatHandle(SafeFileHandle handle)
    {
        if (Unix.StatX(handle, "", AtEmptyPath, StatxMask, out var status) != 0)
            throw Unix.MapError(Marshal.GetLastPInvokeError());
        return status;
    }

    private static bool TryStatAt(SafeFileHandle directory, string name, int flags, out Unix.Statx status)
    {
        if (Unix.StatX(directory, name, flags, StatxMask, out status) == 0) return true;
        var err = Marshal.GetLastPInvokeError();
        if (err == 2) return false;
        throw Unix.MapError(err);
    }

    private static void SetTimesAt(SafeFileHandle directory, string name, DateTimeOffset lastWriteTimeUtc, int flags)
    {
        var times = MakeTimes(lastWriteTimeUtc);
        if (Unix.UtimensAt(directory, name, ref times, flags) != 0)
            throw Unix.MapError(Marshal.GetLastPInvokeError());
    }

    private static void SetTimesHandle(SafeFileHandle handle, DateTimeOffset lastWriteTimeUtc)
    {
        var times = MakeTimes(lastWriteTimeUtc);
        if (Unix.Futimens(handle, ref times) != 0)
            throw Unix.MapError(Marshal.GetLastPInvokeError());
    }

    private static Unix.TimespecPair MakeTimes(DateTimeOffset lastWriteTimeUtc)
    {
        var unixSeconds = lastWriteTimeUtc.ToUnixTimeSeconds();
        var subSecondTicks = Math.Max(0, lastWriteTimeUtc.UtcTicks - DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcTicks);
        return new Unix.TimespecPair
        {
            Access = new Unix.Timespec { TvSec = 0, TvNsec = UtimeOmit },
            Modify = new Unix.Timespec { TvSec = unixSeconds, TvNsec = subSecondTicks * 100 }
        };
    }

    private static void SetModeAt(SafeFileHandle directory, string name, UnixFileMode mode, int flags)
    {
        if (Unix.FchmodAt(directory, name, (uint)(mode & SafeModes), flags) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err is 95 or 22)
            {
                if (Unix.FchmodAt(directory, name, (uint)(mode & SafeModes), 0) == 0) return;
                err = Marshal.GetLastPInvokeError();
            }
            throw Unix.MapError(err);
        }
    }

    private static void ClearDirectoryContents(SafeFileHandle directory)
    {
        var duplicated = Unix.Dup(directory);
        if (duplicated < 0) return;
        var dir = Unix.FdOpenDir(duplicated);
        if (dir == IntPtr.Zero)
        {
            Unix.Close(duplicated);
            return;
        }
        try
        {
            while (true)
            {
                var entry = Unix.ReadDir(dir);
                if (entry == IntPtr.Zero) break;
                var name = ReadDirentName(entry);
                if (name is "." or "..") continue;
                Unix.UnlinkAt(directory, name, 0);
            }
        }
        finally
        {
            Unix.CloseDir(dir);
        }
    }

    private static string ReadDirentName(IntPtr dirent)
    {
        var offset = Marshal.OffsetOf<Unix.LinuxDirent64>(nameof(Unix.LinuxDirent64.Name)).ToInt32();
        return Marshal.PtrToStringUTF8(dirent + offset) ?? "";
    }

    private static class Unix
    {
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        internal struct Statx
        {
            [FieldOffset(0)] internal uint Mask;
            [FieldOffset(20)] internal uint Uid;
            [FieldOffset(28)] internal ushort Mode;
            [FieldOffset(32)] internal long Ino;
            [FieldOffset(40)] internal long Size;
            [FieldOffset(136)] internal uint DevMajor;
            [FieldOffset(140)] internal uint DevMinor;
            [FieldOffset(144)] internal ulong MntId;
        }

        internal static ulong MountIdOf(in Statx status) => (status.Mask & 0x1000U) != 0 ? status.MntId : 0UL;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Timespec
        {
            internal long TvSec;
            internal long TvNsec;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct TimespecPair
        {
            internal Timespec Access;
            internal Timespec Modify;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct LinuxDirent64
        {
            internal ulong Ino;
            internal long Off;
            internal ushort Reclen;
            internal byte Type;
            internal byte Name;
        }

        internal static SafeFileHandle Wrap(int descriptor) => descriptor < 0
            ? throw MapError(Marshal.GetLastPInvokeError())
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);

        internal static Exception MapError(int error) => error switch
        {
            2 => new FileNotFoundException("The restore target entry does not exist."),
            1 or 13 or 20 or 40 => new UnauthorizedAccessException("Access to the restore target entry was denied."),
            _ => new IOException("The restore target operation failed.", error)
        };

        [DllImport("libc", EntryPoint = "geteuid")] internal static extern uint GetEuid();
        [DllImport("libc", EntryPoint = "open", SetLastError = true)] internal static extern int Open(string path, int flags, uint mode);
        [DllImport("libc", EntryPoint = "openat", SetLastError = true)] internal static extern int OpenAt(SafeFileHandle directory, string path, int flags, uint mode);
        [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)] internal static extern int MkDirAt(SafeFileHandle directory, string path, uint mode);
        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)] internal static extern int UnlinkAt(SafeFileHandle directory, string path, int flags);
        [DllImport("libc", EntryPoint = "renameat", SetLastError = true)] internal static extern int RenameAt(SafeFileHandle oldDir, string oldPath, SafeFileHandle newDir, string newPath);
        [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)] internal static extern int RenameAt2(SafeFileHandle oldDir, string oldPath, SafeFileHandle newDir, string newPath, uint flags);
        [DllImport("libc", EntryPoint = "linkat", SetLastError = true)] internal static extern int LinkAt(SafeFileHandle oldDir, string oldPath, SafeFileHandle newDir, string newPath, int flags);
        [DllImport("libc", EntryPoint = "symlinkat", SetLastError = true)] internal static extern int SymlinkAt(string target, SafeFileHandle newDir, string linkPath);
        [DllImport("libc", EntryPoint = "statx", SetLastError = true)] internal static extern int StatX(SafeFileHandle directory, string path, int flags, uint mask, out Statx status);
        [DllImport("libc", EntryPoint = "fchmod", SetLastError = true)] internal static extern int Fchmod(SafeFileHandle fd, uint mode);
        [DllImport("libc", EntryPoint = "fchmodat", SetLastError = true)] internal static extern int FchmodAt(SafeFileHandle dir, string path, uint mode, int flags);
        [DllImport("libc", EntryPoint = "futimens", SetLastError = true)] internal static extern int Futimens(SafeFileHandle fd, ref TimespecPair times);
        [DllImport("libc", EntryPoint = "utimensat", SetLastError = true)] internal static extern int UtimensAt(SafeFileHandle dir, string path, ref TimespecPair times, int flags);
        [DllImport("libc", EntryPoint = "dup", SetLastError = true)] internal static extern int Dup(SafeFileHandle fd);
        [DllImport("libc", EntryPoint = "close", SetLastError = true)] internal static extern int Close(int fd);
        [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)] internal static extern IntPtr FdOpenDir(int fd);
        [DllImport("libc", EntryPoint = "readdir", SetLastError = true)] internal static extern IntPtr ReadDir(IntPtr dir);
        [DllImport("libc", EntryPoint = "closedir", SetLastError = true)] internal static extern int CloseDir(IntPtr dir);
    }
}
