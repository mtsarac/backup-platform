using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.BackupProviders.FileSystem;

[SupportedOSPlatform("windows")]
public static class WindowsBackupAccess
{
    private const uint TokenQuery = 0x0008;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const int TokenPrivileges = 3;
    private const uint SeBackupPrivilege = 17;
    private const uint PrivilegeEnabled = 0x00000002;
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 1;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int ErrorAccessDenied = 5;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LuidAndAttributes
    {
        public Luid Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivilegeState
    {
        public uint PrivilegeCount;
        public LuidAndAttributes Privilege;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int informationClass, IntPtr information, int informationLength, out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAll, ref TokenPrivilegeState newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, char[] filePath, uint filePathSize, uint flags);

    public static bool SetEnabled(bool enabled)
    {
        if (!OpenProcessToken(new IntPtr(-1), TokenQuery | TokenAdjustPrivileges, out var token)) return false;
        try
        {
            var state = new TokenPrivilegeState
            {
                PrivilegeCount = 1,
                Privilege = new LuidAndAttributes { Luid = new Luid { LowPart = SeBackupPrivilege }, Attributes = enabled ? PrivilegeEnabled : 0 }
            };
            if (!AdjustTokenPrivileges(token, false, ref state, Marshal.SizeOf<TokenPrivilegeState>(), IntPtr.Zero, IntPtr.Zero)) return false;
            return Marshal.GetLastWin32Error() == 0 && HasPrivilege(token) == enabled;
        }
        finally { CloseHandle(token); }
    }

    public static bool HasPrivilege()
    {
        if (!OpenProcessToken(new IntPtr(-1), TokenQuery, out var token)) return false;
        try { return HasPrivilege(token); }
        finally { CloseHandle(token); }
    }

    private static bool HasPrivilege(IntPtr token)
    {
        if (!GetTokenInformation(token, TokenPrivileges, IntPtr.Zero, 0, out var length))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 122) return false;
        }
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetTokenInformation(token, TokenPrivileges, buffer, length, out _)) return false;
            var count = (int)Marshal.ReadInt32(buffer);
            var entrySize = Marshal.SizeOf<LuidAndAttributes>();
            for (var index = 0; index < count; index++)
            {
                var entry = Marshal.PtrToStructure<LuidAndAttributes>(IntPtr.Add(buffer, 4 + index * entrySize));
                if (entry.Luid.LowPart == SeBackupPrivilege && entry.Luid.HighPart == 0 && (entry.Attributes & PrivilegeEnabled) != 0) return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static (FileStream Stream, string RealPath) OpenForBackupRead(string path)
    {
        var nativePath = ExtendedPath(path);
        var handle = CreateFile(nativePath, GenericRead, FileShareRead, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics | FileFlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            var hresult = unchecked((int)(0x80070000u | (uint)error));
            throw error switch
            {
                ErrorAccessDenied => new UnauthorizedAccessException($"Access to '{path}' was denied.") { HResult = hresult },
                ErrorFileNotFound => new FileNotFoundException($"The source file '{path}' is no longer available.", path) { HResult = hresult },
                ErrorPathNotFound => new DirectoryNotFoundException($"The source folder of '{path}' is no longer available.") { HResult = hresult },
                _ => new IOException($"Opening '{path}' for backup read failed with Win32 error {error}.") { HResult = hresult }
            };
        }
        try
        {
            var real = nativePath.StartsWith(@"\\?\HarddiskVolumeShadowCopy", StringComparison.OrdinalIgnoreCase)
                ? NormalizeFinalPath(Path.GetFullPath(nativePath))
                : NormalizeFinalPath(FinalPath(handle));
            return (new FileStream(handle, FileAccess.Read, 64 * 1024, isAsync: true), real);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static string ExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path[2..];
        return Path.IsPathFullyQualified(path) ? @"\\?\" + path : path;
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[4096];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length) throw new UnauthorizedAccessException("The opened source file could not be resolved.");
        return new string(buffer, 0, (int)length);
    }

    public static string NormalizeFinalPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
