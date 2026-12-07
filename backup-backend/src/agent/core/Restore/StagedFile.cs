using System.Runtime.InteropServices;

namespace BackupPlatform.Agent.Core.Restore;

internal static class StagedFile
{
    private const UnixFileMode EngineReadable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
    private const int StatxGroupOffset = 24;
    private const int StatxBufferBytes = 256;
    private const int CurrentDirectory = -100;
    private const uint StatxGid = 0x10;

    public static FileStream CreateNew(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 1,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, options);
        }

        options.UnixCreateMode = EngineReadable;
        var file = new FileStream(path, options);
        try
        {
            File.SetUnixFileMode(file.SafeFileHandle, EngineReadable);
            AdoptGroup(file, Path.GetDirectoryName(path)!);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static void AdoptGroup(FileStream file, string directory)
    {
        var buffer = new byte[StatxBufferBytes];
        if (Statx(CurrentDirectory, directory, 0, StatxGid, buffer) != 0)
        {
            throw new IOException("The group of the staging directory could not be read.", Marshal.GetLastPInvokeError());
        }

        var group = BitConverter.ToUInt32(buffer, StatxGroupOffset);
        if (Fchown((int)file.SafeFileHandle.DangerousGetHandle(), uint.MaxValue, group) != 0)
        {
            throw new IOException("The staged file could not be given the group of the staging directory.", Marshal.GetLastPInvokeError());
        }
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directoryFd, string path, int flags, uint mask, byte[] buffer);

    [DllImport("libc", EntryPoint = "fchown", SetLastError = true)]
    private static extern int Fchown(int fd, uint owner, uint group);
}
