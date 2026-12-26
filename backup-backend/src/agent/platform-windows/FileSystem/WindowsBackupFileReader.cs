using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using BackupPlatform.BackupProviders.FileSystem;

namespace BackupPlatform.Agent.Platform.Windows.FileSystem;

[SupportedOSPlatform("windows")]
public sealed class WindowsBackupFileReader : IBackupFileReader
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

    public async Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), TokenQuery | TokenDuplicate | TokenAdjustPrivileges, out var process))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The agent process token could not be opened.");
        IntPtr duplicate;
        try
        {
            if (!Native.DuplicateTokenEx(process, TokenQuery | TokenDuplicate | TokenAdjustPrivileges | TokenImpersonate,
                    IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out duplicate))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The backup read token could not be duplicated.");
        }
        finally { Native.CloseHandle(process); }
        try
        {
            if (!Native.LookupPrivilegeValue(null, "SeBackupPrivilege", out var luid))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SeBackupPrivilege could not be looked up.");
            var privileges = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Privilege = new LuidAndAttributes { Luid = luid, Attributes = SePrivilegeEnabled }
            };
            if (!Native.AdjustTokenPrivileges(duplicate, false, ref privileges, Marshal.SizeOf<TokenPrivileges>(), IntPtr.Zero, IntPtr.Zero)
                || Marshal.GetLastWin32Error() != 0)
                throw new Win32Exception(Marshal.GetLastWin32Error() == ErrorNotAllAssigned ? ErrorAccessDenied : Marshal.GetLastWin32Error(),
                    "SeBackupPrivilege is not held or could not be enabled on the backup read token.");
            using var identity = new WindowsIdentity(duplicate);
            return await WindowsIdentity.RunImpersonatedAsync(identity.AccessToken, operation).ConfigureAwait(false);
        }
        finally { Native.CloseHandle(duplicate); }
    }

    public IReadOnlyList<FileSystemInfo> ListDirectory(string directoryPath)
    {
        using var handle = WindowsBackupPaths.OpenBackupHandle(directoryPath);
        var final = WindowsBackupPaths.FinalPath(handle);
        var expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        if (!string.Equals(Path.TrimEndingDirectorySeparator(final), expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("A source directory resolves outside its path.");
        return new DirectoryInfo(directoryPath).EnumerateFileSystemInfos().ToArray();
    }

    public FileStream OpenForRead(string path, string allowedRoot)
    {
        var handle = WindowsBackupPaths.OpenBackupHandle(path);
        try
        {
            WindowsBackupPaths.RequireWithin(WindowsBackupPaths.FinalPath(handle), allowedRoot);
            return new FileStream(handle, FileAccess.Read, 64 * 1024, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct LuidAndAttributes
    {
        public Luid Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public LuidAndAttributes Privilege;
    }

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern bool DuplicateTokenEx(IntPtr existingToken, uint desiredAccess, IntPtr tokenAttributes,
            int impersonationLevel, int tokenType, out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState,
            int bufferLength, IntPtr previousState, IntPtr returnLength);
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsBackupPaths
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileFlagOverlapped = 0x40000000;

    public static SafeFileHandle OpenBackupHandle(string path)
    {
        var handle = Native.CreateFile(path, GenericRead, FileShareAll, IntPtr.Zero, OpenExisting,
            FileFlagBackupSemantics | FileFlagSequentialScan | FileFlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"A source file could not be opened: {path}");
        return handle;
    }

    public static string FinalPath(SafeFileHandle handle)
    {
        var capacity = 1024;
        while (true)
        {
            var buffer = new StringBuilder(capacity);
            var length = Native.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The final path of an opened source handle could not be resolved.");
            if (length > capacity)
            {
                capacity = (int)length;
                continue;
            }
            var final = buffer.ToString(0, (int)length);
            if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
            if (final.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) && final.Length > 5
                && char.IsAsciiLetter(final[4]) && final[5] == ':') return final[4..];
            return final;
        }
    }

    public static void RequireWithin(string finalPath, string allowedRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!finalPath.Equals(root, comparison) && !finalPath.StartsWith(prefix, comparison))
            throw new IOException("An opened source handle resolves outside the chosen source.");
    }

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern uint GetFinalPathNameByHandle(SafeFileHandle hFile, StringBuilder lpszFilePath,
            uint cchFilePath, uint dwFlags);
    }
}
