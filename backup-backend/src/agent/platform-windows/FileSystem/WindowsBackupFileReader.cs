using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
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
                throw new Win32Exception(Marshal.GetLastWin32Error() == 1300 ? 5 : Marshal.GetLastWin32Error(),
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
