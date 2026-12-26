using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.BackupProviders.FileSystem;

public interface IBackupFileReader
{
    Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation);
    IReadOnlyList<FileSystemInfo> ListDirectory(string directoryPath);
    FileStream OpenForRead(string path, string allowedRoot);
}

[SupportedOSPlatform("windows")]
public static class WindowsBackupPaths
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
        if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), $"A source file could not be opened: {path}");
        return handle;
    }

    public static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new System.Text.StringBuilder(1024);
        var length = Native.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The final path of an opened source handle could not be resolved.");
        var final = buffer.ToString(0, (int)length);
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
        if (final.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) && final.Length > 5
            && char.IsAsciiLetter(final[4]) && final[5] == ':') return final[4..];
        return final;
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
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern uint GetFinalPathNameByHandle(SafeFileHandle hFile, System.Text.StringBuilder lpszFilePath,
            uint cchFilePath, uint dwFlags);
    }
}

public sealed class BclBackupFileReader : IBackupFileReader
{
    public static readonly BclBackupFileReader Instance = new();

    public Task<T> WithBackupPrivilegeAsync<T>(Func<Task<T>> operation) => operation();

    public IReadOnlyList<FileSystemInfo> ListDirectory(string directoryPath) =>
        new DirectoryInfo(directoryPath).EnumerateFileSystemInfos().ToArray();

    public FileStream OpenForRead(string path, string allowedRoot) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
}
