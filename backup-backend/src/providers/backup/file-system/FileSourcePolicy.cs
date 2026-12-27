using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.BackupProviders.FileSystem;

public sealed record FileSourceStat(long SizeBytes, DateTimeOffset LastWriteTimeUtc, UnixFileMode? UnixMode);
public sealed class NonRegularFileException(string message) : UnauthorizedAccessException(message);

public sealed class FileSourcePolicy
{
    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
    private static readonly int NoFollow = Arm ? 0x8000 : 0x20000;
    private static readonly int DirectoryFlag = Arm ? 0x4000 : 0x10000;
    private static readonly int DirectoryFlags = DirectoryFlag | NoFollow | 0x80000;
    private static readonly int ReadOnlyFlags = NoFollow | 0x800 | 0x80000;
    private const int AtSymlinkNoFollow = 0x100;
    private const int AtEmptyPath = 0x1000;
    private const int AtEaccess = 0x200;
    private const int StatxMask = 0x1 | 0x2 | 0x40 | 0x100 | 0x200;
    private const int RegularMode = 0x8000;
    private const int DirectoryMode = 0x4000;
    private const int SymlinkMode = 0xA000;
    private const int LockSharedNonBlocking = 1 | 4;

    private static readonly string[] AgentSubfolders = ["identity", "staging", "updates", "supervisor", "releases", "current"];

    private readonly string[] _blockedPaths;
    private readonly string[] _blockedPrefixes;
    private readonly HashSet<(long Dev, long Ino)> _identities;
    private readonly bool _failClosed;

    public FileSourcePolicy(IReadOnlyList<string>? excluded)
    {
        var entries = excluded ?? [];
        _blockedPaths = entries.Where(entry => !string.IsNullOrWhiteSpace(entry) && !entry.EndsWith('*'))
            .Select(entry => Path.TrimEndingDirectorySeparator(OperatingSystem.IsWindows() ? Path.GetFullPath(entry) : FileSourceBrowser.RealPath(entry))).ToArray();
        _blockedPrefixes = entries.Where(entry => !string.IsNullOrWhiteSpace(entry) && entry.EndsWith('*'))
            .Select(entry => entry[..^1]).ToArray();
        var (identities, failClosed) = OperatingSystem.IsWindows() ? ([], false) : IdentitiesOf(Expand(entries), failOnDenied: true);
        _identities = identities;
        _failClosed = failClosed;
    }

    public static Task WithBackupPrivilegeAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return OperatingSystem.IsWindows() ? Windows.WithBackupPrivilegeAsync(operation) : operation();
    }

    public static Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return OperatingSystem.IsWindows() ? Windows.WithBackupPrivilegeAsync(operation) : operation();
    }

    public static FileSourcePolicy For(FileSystemRoot root) => new(root.ExcludedPaths);

    public void EnsureVerified()
    {
        if (_failClosed) throw new UnauthorizedAccessException("The excluded file-source paths could not be verified.");
    }

    public bool CanRead(string fullPath) => IsAllowed(fullPath);

    public bool CanShow(string fullPath) => IsAllowed(fullPath);

    public bool CanCreateDirectory(string fullPath)
    {
        if (_failClosed) return false;
        var resolved = FileSourceBrowser.RealPath(fullPath);
        if (IsTextExcluded(resolved)) return false;
        if (OperatingSystem.IsWindows() || _identities.Count == 0) return true;
        var (identities, failClosed) = IdentitiesOf([resolved]);
        return !failClosed && identities.All(identity => !_identities.Contains(identity));
    }

    public bool CanRestoreTo(string fullPath) => !AgentFolderPolicy.IsForbiddenRestoreTarget(fullPath);

    public bool CanUseAsOwnDisk(string fullPath, string? readyStorageDirectory = null)
    {
        if (AgentFolderPolicy.IsForbiddenDiskTarget(fullPath)) return false;
        var resolved = FileSourceBrowser.RealPath(fullPath);
        if (!string.IsNullOrWhiteSpace(readyStorageDirectory))
        {
            var ready = FileSourceBrowser.RealPath(readyStorageDirectory);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (resolved.Equals(ready, comparison) || resolved.StartsWith(ready + Path.DirectorySeparatorChar, comparison))
                return true;
        }
        return CanCreateDirectory(resolved);
    }

    public bool IsAllowed(string fullPath)
    {
        if (_failClosed) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        if (IsTextExcluded(full)) return false;
        var parent = Path.GetDirectoryName(full);
        var leaf = Path.GetFileName(full);
        var parentResolved = string.IsNullOrEmpty(parent) ? null : FileSourceBrowser.RealPath(parent);
        var candidate = string.IsNullOrEmpty(parentResolved) || string.IsNullOrEmpty(leaf)
            ? full
            : Path.Combine(parentResolved, leaf);
        if (IsTextExcluded(candidate)) return false;
        if (OperatingSystem.IsWindows() || _identities.Count == 0) return true;
        var (identities, failClosed) = IdentitiesOf([candidate]);
        return !failClosed && identities.All(identity => !_identities.Contains(identity));
    }

    public bool IsTextExcluded(string fullPath)
    {
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var blocked in _blockedPaths)
            if (candidate.Equals(blocked, comparison) || candidate.StartsWith(blocked + Path.DirectorySeparatorChar, comparison))
                return true;
        foreach (var prefix in _blockedPrefixes)
            if (candidate.StartsWith(prefix, comparison)) return true;
        return false;
    }

    public (FileStream Stream, FileSourceStat Stat) OpenRead(string fullPath)
    {
        if (OperatingSystem.IsWindows()) return OpenReadWindows(fullPath);
        if (OperatingSystem.IsLinux()) return OpenReadLinux(fullPath);
        throw new PlatformNotSupportedException();
    }

    public bool CanWriteDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return false;
        if (OperatingSystem.IsWindows())
        {
            using var handle = Windows.Open(directory, 0x2, 0x7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
            return !handle.IsInvalid;
        }
        return Unix.FaccessAt(-1, directory, 3, AtEaccess) == 0;
    }

    public static FileSourceStat StatHandle(SafeFileHandle handle)
    {
        var opened = StatAt(handle, "", AtEmptyPath);
        RequireRegular(opened);
        return StatOf(opened);
    }

    [SupportedOSPlatform("linux")]
    internal SafeFileHandle OpenDirectoryRoot(string rootDirectory)
    {
        EnsureVerified();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        if (full.Length == 0) full = "/";
        if (IsTextExcluded(full)) throw new UnauthorizedAccessException("The path is excluded from the file source.");
        var current = Unix.Wrap(Unix.Open("/", DirectoryFlags, 0));
        try
        {
            var prefix = "";
            foreach (var part in full.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var status = StatAt(current, part, AtSymlinkNoFollow);
                RequireDirectory(status);
                prefix += "/" + part;
                if (IsTextExcluded(prefix) || _identities.Contains(Identity(status)))
                    throw new UnauthorizedAccessException("The path is excluded from the file source.");
                var next = Unix.Wrap(Unix.OpenAt(current, part, DirectoryFlags, 0));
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

    [SupportedOSPlatform("linux")]
    internal bool TryOpenSubdirectory(SafeFileHandle parentDirectory, string name, string fullPath, out SafeFileHandle? handle, out FileSourceStat? stat)
    {
        if (IsTextExcluded(fullPath))
        {
            handle = null;
            stat = null;
            return false;
        }
        var opened = Unix.Wrap(Unix.OpenAt(parentDirectory, name, DirectoryFlags, 0));
        try
        {
            var status = StatAt(opened, "", AtEmptyPath);
            if (_identities.Contains(Identity(status)))
            {
                opened.Dispose();
                handle = null;
                stat = null;
                return false;
            }
            handle = opened;
            stat = StatOf(status);
            return true;
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("linux")]
    internal bool IsEntryAllowed(SafeFileHandle parentDirectory, string name, string fullPath)
    {
        if (IsTextExcluded(fullPath)) return false;
        if (_identities.Count == 0) return true;
        try
        {
            var status = StatAt(parentDirectory, name, AtSymlinkNoFollow);
            return !_identities.Contains(Identity(status));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("linux")]
    internal (FileStream Stream, FileSourceStat Stat) OpenReadAt(SafeFileHandle parentDirectory, string name, string fullPath)
    {
        EnsureVerified();
        if (IsTextExcluded(fullPath)) throw new UnauthorizedAccessException("The path is excluded from the file source.");
        var entryStatus = StatAt(parentDirectory, name, AtSymlinkNoFollow);
        if ((entryStatus.Mode & 0xf000) == SymlinkMode)
            throw new UnauthorizedAccessException("A symbolic link cannot be opened as a file.");
        RequireRegular(entryStatus);
        if (_identities.Contains(Identity(entryStatus)))
            throw new UnauthorizedAccessException("The path is excluded from the file source.");
        var descriptor = Unix.OpenAt(parentDirectory, name, ReadOnlyFlags, 0);
        var handle = Unix.Wrap(descriptor);
        try
        {
            var opened = StatAt(handle, "", AtEmptyPath);
            RequireRegular(opened);
            if (_identities.Contains(Identity(opened)))
                throw new UnauthorizedAccessException("The path is excluded from the file source.");
            if (Unix.Flock(handle, LockSharedNonBlocking) != 0)
            {
                var code = Marshal.GetLastPInvokeError();
                if (code is 11 or 35) throw new IOException("The source file is locked by another process.", code);
            }
            return (new FileStream(handle, FileAccess.Read, 1, isAsync: false), StatOf(opened));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("linux")]
    private (FileStream Stream, FileSourceStat Stat) OpenReadLinux(string fullPath)
    {
        EnsureVerified();
        var full = Path.GetFullPath(fullPath);
        if (!full.StartsWith('/')) throw new ArgumentException("An absolute path is required.", nameof(fullPath));
        var parts = full.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new UnauthorizedAccessException("A directory cannot be opened as a file.");
        var current = Unix.Wrap(Unix.Open("/", DirectoryFlags, 0));
        var prefix = "";
        try
        {
            for (var index = 0; index < parts.Length - 1; index++)
            {
                var part = parts[index];
                var status = StatAt(current, part, AtSymlinkNoFollow);
                RequireDirectory(status);
                prefix += "/" + part;
                if (IsTextExcluded(prefix) || _identities.Contains(Identity(status)))
                    throw new UnauthorizedAccessException("The path is excluded from the file source.");
                var next = Unix.Wrap(Unix.OpenAt(current, part, DirectoryFlags, 0));
                current.Dispose();
                current = next;
            }
            var name = parts[^1];
            prefix += "/" + name;
            return OpenReadAt(current, name, prefix);
        }
        finally { current.Dispose(); }
    }

    [SupportedOSPlatform("windows")]
    private (FileStream Stream, FileSourceStat Stat) OpenReadWindows(string fullPath)
    {
        var path = Path.GetFullPath(fullPath);
        if (IsTextExcluded(path)) throw new UnauthorizedAccessException("The path is excluded from the file source.");
        var handle = Windows.OpenBackupHandle(path);
        try
        {
            if (!path.StartsWith(@"\\?\GLOBALROOT\Device\", StringComparison.OrdinalIgnoreCase))
            {
                var final = Windows.FinalPath(handle);
                var expected = Path.TrimEndingDirectorySeparator(path);
                if (!Path.TrimEndingDirectorySeparator(final).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("An opened source handle resolves outside its path.");
                if (IsTextExcluded(final)) throw new UnauthorizedAccessException("The path is excluded from the file source.");
            }
            var info = new FileInfo(path);
            return (new FileStream(handle, FileAccess.Read, 64 * 1024, isAsync: true),
                new FileSourceStat(info.Length, info.LastWriteTimeUtc, null));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static IEnumerable<string> Expand(IEnumerable<string> entries)
    {
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            if (!entry.EndsWith('*')) { yield return entry; continue; }
            var prefix = entry[..^1];
            var parent = Path.GetDirectoryName(prefix.TrimEnd('/'));
            var leaf = Path.GetFileName(prefix.TrimEnd('/'));
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf) || !Directory.Exists(parent)) continue;
            foreach (var match in Directory.EnumerateDirectories(parent, leaf + "*"))
            {
                yield return match;
                foreach (var subfolder in AgentSubfolders)
                {
                    var child = Path.Combine(match, subfolder);
                    if (Directory.Exists(child)) yield return child;
                }
            }
        }
    }

    private static (HashSet<(long Dev, long Ino)> Identities, bool FailClosed) IdentitiesOf(IEnumerable<string> paths, bool failOnDenied = false)
    {
        var rootOnly = new HashSet<string>(StringComparer.Ordinal) { "/proc", "/sys", "/dev", "/run", "/lost+found" };
        var result = new HashSet<(long, long)>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            SafeFileHandle? current = null;
            var full = Path.GetFullPath(path);
            try
            {
                current = Unix.Wrap(Unix.Open("/", DirectoryFlags, 0));
                var parts = full.Split('/', StringSplitOptions.RemoveEmptyEntries);
                for (var index = 0; index < parts.Length; index++)
                {
                    var status = StatAt(current, parts[index], AtSymlinkNoFollow);
                    if (index == parts.Length - 1) result.Add(Identity(status));
                    if ((status.Mode & 0xf000) != DirectoryMode) break;
                    var next = Unix.Wrap(Unix.OpenAt(current, parts[index], DirectoryFlags, 0));
                    current.Dispose();
                    current = next;
                }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException)
            {
                if (failOnDenied && !rootOnly.Contains(full)) return ([], true);
            }
            finally { current?.Dispose(); }
        }
        return (result, false);
    }

    private static Unix.Statx StatAt(SafeFileHandle directory, string name, int flags)
    {
        if (Unix.StatX(directory, name, flags, StatxMask, out var status) != 0)
            throw Unix.MapError(Marshal.GetLastPInvokeError());
        return status;
    }

    private static void RequireDirectory(Unix.Statx status)
    {
        if ((status.Mode & 0xf000) != DirectoryMode)
            throw new UnauthorizedAccessException("A symbolic link or non-directory cannot be entered.");
    }

    private static void RequireRegular(Unix.Statx status)
    {
        if ((status.Mode & 0xf000) != RegularMode)
            throw new NonRegularFileException("Only regular files can be read from a file source.");
    }

    private static (long Dev, long Ino) Identity(Unix.Statx status) => (((long)status.DevMajor << 32) | status.DevMinor, status.Ino);

    private static FileSourceStat StatOf(Unix.Statx status) => new(
        status.Size,
        DateTimeOffset.FromUnixTimeSeconds(status.MtimeSeconds).AddTicks(status.MtimeNanoseconds / 100),
        (UnixFileMode)(status.Mode & 0x1FF));

    private static class Unix
    {
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        internal struct Statx
        {
            [FieldOffset(28)] internal ushort Mode;
            [FieldOffset(32)] internal long Ino;
            [FieldOffset(40)] internal long Size;
            [FieldOffset(112)] internal long MtimeSeconds;
            [FieldOffset(120)] internal uint MtimeNanoseconds;
            [FieldOffset(136)] internal uint DevMajor;
            [FieldOffset(140)] internal uint DevMinor;
        }

        internal static SafeFileHandle Wrap(int descriptor) => descriptor < 0
            ? throw MapError(Marshal.GetLastPInvokeError())
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);

        internal static Exception MapError(int error) => error switch
        {
            2 => new FileNotFoundException("The file source entry does not exist."),
            1 or 13 or 20 or 40 => new UnauthorizedAccessException("Access to the file source entry was denied."),
            _ => new IOException("The file source entry could not be opened.", error)
        };

        [DllImport("libc", EntryPoint = "open", SetLastError = true)] internal static extern int Open(string path, int flags, uint mode);
        [DllImport("libc", EntryPoint = "openat", SetLastError = true)] internal static extern int OpenAt(SafeFileHandle directory, string path, int flags, uint mode);
        [DllImport("libc", EntryPoint = "statx", SetLastError = true)] internal static extern int StatX(SafeFileHandle directory, string path, int flags, uint mask, out Statx status);
        [DllImport("libc", EntryPoint = "faccessat", SetLastError = true)] internal static extern int FaccessAt(int directory, string path, int mode, int flags);
        [DllImport("libc", EntryPoint = "flock", SetLastError = true)] internal static extern int Flock(SafeFileHandle fd, int operation);
    }

    [SupportedOSPlatform("windows")]
    private static class Windows
    {
        private const uint TokenQuery = 0x0008;
        private const uint TokenDuplicate = 0x0002;
        private const uint TokenAdjustPrivileges = 0x0020;
        private const uint TokenImpersonate = 0x0004;
        private const uint SePrivilegeEnabled = 0x00000002;
        private const int SecurityImpersonation = 2;
        private const int TokenImpersonation = 2;
        private const int ErrorNotAllAssigned = 1300;
        private const int ErrorAccessDenied = 5;
        private const uint GenericRead = 0x80000000;
        private const uint FileShareAll = 0x00000007;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const uint FileFlagSequentialScan = 0x08000000;
        private const uint FileFlagOverlapped = 0x40000000;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Luid { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct LuidAndAttributes { public Luid Luid; public uint Attributes; }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivileges { public uint PrivilegeCount; public LuidAndAttributes Privilege; }

        public static Task WithBackupPrivilegeAsync(Func<Task> operation) =>
            RunWithPrivilegeAsync(async () => { await operation().ConfigureAwait(false); return 0; });

        public static Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation) =>
            RunWithPrivilegeAsync(operation);

        private static async Task<T> RunWithPrivilegeAsync<T>(Func<Task<T>> operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery | TokenDuplicate | TokenAdjustPrivileges, out var process))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The agent process token could not be opened.");
            IntPtr duplicate;
            try
            {
                if (!DuplicateTokenEx(process, TokenQuery | TokenDuplicate | TokenAdjustPrivileges | TokenImpersonate,
                        IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out duplicate))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The backup read token could not be duplicated.");
            }
            finally { CloseHandle(process); }
            try
            {
                if (!LookupPrivilegeValue(null, "SeBackupPrivilege", out var luid))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SeBackupPrivilege could not be looked up.");
                var privileges = new TokenPrivileges
                {
                    PrivilegeCount = 1,
                    Privilege = new LuidAndAttributes { Luid = luid, Attributes = SePrivilegeEnabled }
                };
                if (!AdjustTokenPrivileges(duplicate, false, ref privileges, Marshal.SizeOf<TokenPrivileges>(), IntPtr.Zero, IntPtr.Zero)
                    || Marshal.GetLastWin32Error() != 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error() == ErrorNotAllAssigned ? ErrorAccessDenied : Marshal.GetLastWin32Error(),
                        "SeBackupPrivilege is not held or could not be enabled on the backup read token.");
                using var identity = new WindowsIdentity(duplicate);
                return await WindowsIdentity.RunImpersonatedAsync(identity.AccessToken, operation).ConfigureAwait(false);
            }
            finally { CloseHandle(duplicate); }
        }

        internal static SafeFileHandle OpenBackupHandle(string path)
        {
            var handle = Open(path, GenericRead, FileShareAll, IntPtr.Zero, OpenExisting,
                FileFlagBackupSemantics | FileFlagSequentialScan | FileFlagOverlapped, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"A source file could not be opened: {path}");
            return handle;
        }

        internal static string FinalPath(SafeFileHandle handle)
        {
            var capacity = 1024;
            while (true)
            {
                var buffer = new StringBuilder(capacity);
                var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The final path of an opened source handle could not be resolved.");
                if (length > capacity) { capacity = (int)length; continue; }
                var final = buffer.ToString(0, (int)length);
                if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
                if (final.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) && final.Length > 5
                    && char.IsAsciiLetter(final[4]) && final[5] == ':') return final[4..];
                return final;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr existingToken, uint desiredAccess, IntPtr tokenAttributes,
            int impersonationLevel, int tokenType, out IntPtr newToken);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState,
            int bufferLength, IntPtr previousState, IntPtr returnLength);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle Open(string path, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
            uint creationDisposition, uint flags, IntPtr templateFile);
        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
    }
}
