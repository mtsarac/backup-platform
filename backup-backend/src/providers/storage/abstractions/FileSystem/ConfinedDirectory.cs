using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.StorageProviders.Abstractions.FileSystem;

internal sealed class ConfinedDirectory : IDisposable
{
    internal enum EntryKind
    {
        Missing,
        File,
        Directory,
        Reparse
    }

    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
    private static readonly int NoFollow = Arm ? 0x8000 : 0x20000;
    private static readonly int DirectoryFlag = Arm ? 0x4000 : 0x10000;
    private static readonly int DirectoryFlags = DirectoryFlag | NoFollow | 0x80000;
    private const int CreateFlag = 64;
    private const int ExclusiveFlag = 128;
    private const int WriteFlag = 1;
    private const int ReadWriteFlag = 2;

    private readonly string _root;
    private readonly List<SafeFileHandle> _handles = [];
    private string _currentPath = "";

    private ConfinedDirectory(string root)
    {
        _root = FileSystemStorageRoot.Normalize(root);
    }

    public static ConfinedDirectory Open(string resolvedRoot)
    {
        var directory = new ConfinedDirectory(resolvedRoot);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(directory._root)!;
                directory._currentPath = root;
                directory.OpenWindowsDirectory(root, create: false);
                directory.Walk(directory._root[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries), create: false);
            }
            else
            {
                directory._handles.Add(Unix.Wrap(Unix.Open("/", DirectoryFlags)));
                directory.Walk(directory._root.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries), create: false);
            }

            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private SafeFileHandle Current => _handles[^1];

    public void EnsureDirectory(IReadOnlyList<string> segments) => Walk(segments, create: true);

    public FileStream OpenFileStream(string name, FileMode mode, FileAccess access)
    {
        var handle = OpenFile(name, mode, access);
        return new FileStream(handle, access, 1, isAsync: true);
    }

    public SafeFileHandle OpenFile(string name, FileMode mode, FileAccess access)
    {
        if (OperatingSystem.IsWindows())
        {
            return OpenWindowsFile(name, mode, access);
        }

        var flags = (access == FileAccess.Read ? 0 : access == FileAccess.Write ? WriteFlag : ReadWriteFlag) | NoFollowMask | 0x80000;
        if (mode is FileMode.CreateNew)
        {
            flags |= CreateFlag | ExclusiveFlag;
        }
        else if (mode is FileMode.OpenOrCreate)
        {
            flags |= CreateFlag;
        }

        var descriptor = Unix.OpenAt(Current, name, flags, 384);
        if (descriptor < 0)
        {
            throw Unix.MapError(Marshal.GetLastPInvokeError());
        }

        var handle = Unix.Wrap(descriptor);
        try
        {
            Unix.RequireRegularFile(handle);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public EntryKind KindOf(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            var path = Path.Combine(_currentPath, name);
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return EntryKind.Missing;
            }

            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return EntryKind.Reparse;
            }

            return (attributes & FileAttributes.Directory) != 0 ? EntryKind.Directory : EntryKind.File;
        }

        if (Unix.StatX(Current, name, 0x100, 0x1, out var status) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 2)
            {
                return EntryKind.Missing;
            }

            throw Unix.MapError(error);
        }

        return (status.Mode & 0xf000) switch
        {
            0x8000 => EntryKind.File,
            0x4000 => EntryKind.Directory,
            0xa000 => EntryKind.Reparse,
            _ => EntryKind.Reparse
        };
    }

    public void EnsureKeyIsFree(string name, bool replace)
    {
        switch (KindOf(name))
        {
            case EntryKind.Missing:
                return;
            case EntryKind.Directory:
                throw new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key.");
            case EntryKind.Reparse:
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");
            default:
                if (!replace)
                {
                    throw new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key.");
                }

                return;
        }
    }

    public void RequireRegularOrMissing(string name)
    {
        if (KindOf(name) is EntryKind.Directory or EntryKind.Reparse)
        {
            throw new StorageException(StorageFailureKind.AccessDenied, "The retained upload is not a regular file.");
        }
    }

    public void Publish(string temporaryName, string finalName, bool replace)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Move(Path.Combine(_currentPath, temporaryName), Path.Combine(_currentPath, finalName), replace);
            return;
        }

        if (replace)
        {
            if (Unix.RenameAt(Current, temporaryName, Current, finalName) == 0)
            {
                return;
            }

            throw Unix.MapPublishError(Marshal.GetLastPInvokeError());
        }

        try
        {
            if (Unix.RenameAt2(Current, temporaryName, Current, finalName, 1) == 0)
            {
                return;
            }

            var error = Marshal.GetLastPInvokeError();
            if (error is not (22 or 38 or 95))
            {
                throw Unix.MapPublishError(error);
            }
        }
        catch (EntryPointNotFoundException)
        {
        }

        if (Unix.LinkAt(Current, temporaryName, Current, finalName, 0) != 0)
        {
            throw Unix.MapPublishError(Marshal.GetLastPInvokeError());
        }

        Unix.UnlinkAt(Current, temporaryName, 0);
    }

    public void DeleteQuietly(string name)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                File.Delete(Path.Combine(_currentPath, name));
                return;
            }

            if (Unix.UnlinkAt(Current, name, 0) != 0 && Marshal.GetLastPInvokeError() != 2)
            {
                throw Unix.MapError(Marshal.GetLastPInvokeError());
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or StorageException)
        {
        }
    }

    public DateTimeOffset GetLastWriteTimeUtc(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(_currentPath, name)), TimeSpan.Zero);
        }

        if (Unix.StatX(Current, name, 0x100, 0x40, out var status) != 0)
        {
            throw Unix.MapError(Marshal.GetLastPInvokeError());
        }

        return DateTimeOffset.FromUnixTimeSeconds(status.MtimeSeconds).AddTicks(status.MtimeNanoseconds / 100);
    }

    public void Dispose()
    {
        for (var index = _handles.Count - 1; index >= 0; index--)
        {
            _handles[index].Dispose();
        }

        _handles.Clear();
    }

    private void Walk(IReadOnlyList<string> segments, bool create)
    {
        foreach (var segment in segments)
        {
            if (OperatingSystem.IsWindows())
            {
                _currentPath = Path.Combine(_currentPath, segment);
                OpenWindowsDirectory(_currentPath, create);
            }
            else
            {
                WalkUnix(segment, create);
            }
        }
    }

    private void WalkUnix(string segment, bool create)
    {
        var parent = Current;
        var descriptor = Unix.OpenAt(parent, segment, DirectoryFlags, 0);
        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != 2 || !create)
            {
                throw Unix.MapWalkError(error);
            }

            if (Unix.MkDirAt(parent, segment, 448) != 0 && Marshal.GetLastPInvokeError() != 17)
            {
                throw Unix.MapWalkError(Marshal.GetLastPInvokeError());
            }

            descriptor = Unix.OpenAt(parent, segment, DirectoryFlags, 0);
            if (descriptor < 0)
            {
                throw Unix.MapWalkError(Marshal.GetLastPInvokeError());
            }
        }

        _handles.Add(Unix.Wrap(descriptor));
    }

    private void OpenWindowsDirectory(string path, bool create)
    {
        if (create && !Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");
        }

        var handle = Windows.CreateFile(path, 0x1, 0x1 | 0x2, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw Windows.MapError(Marshal.GetLastPInvokeError());
        }

        _handles.Add(handle);
    }

    private SafeFileHandle OpenWindowsFile(string name, FileMode mode, FileAccess access)
    {
        var path = Path.Combine(_currentPath, name);
        var creation = mode switch
        {
            FileMode.CreateNew => 1u,
            FileMode.OpenOrCreate => 4u,
            _ => 3u
        };
        var desired = access switch
        {
            FileAccess.Read => 0x80000000u,
            FileAccess.Write => 0x40000000u,
            _ => 0xC0000000u
        };
        var handle = Windows.CreateFile(path, desired, 0, IntPtr.Zero, creation, 0x80 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw Windows.MapError(Marshal.GetLastPInvokeError());
        }

        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || Directory.Exists(path))
        {
            handle.Dispose();
            throw new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");
        }

        return handle;
    }

    private static class Unix
    {
        internal static SafeFileHandle Wrap(int descriptor) => descriptor < 0
            ? throw MapError(Marshal.GetLastPInvokeError())
            : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);

        internal static void RequireRegularFile(SafeFileHandle handle)
        {
            if (StatX(handle, "", 0x1000, 0x1, out var status) != 0)
            {
                throw MapError(Marshal.GetLastPInvokeError());
            }

            if ((status.Mode & 0xf000) != 0x8000)
            {
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage location is not a regular file.");
            }
        }

        internal static Exception MapError(int error) => error switch
        {
            2 => new StorageException(StorageFailureKind.NotFound, "The stored object does not exist."),
            1 or 13 or 20 or 40 => new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed."),
            _ => new IOException("The storage could not be opened.", error)
        };

        internal static Exception MapWalkError(int error) => error switch
        {
            2 => new StorageException(StorageFailureKind.InvalidConfiguration, "The storage root is not available."),
            _ => MapError(error)
        };

        internal static Exception MapPublishError(int error) => error switch
        {
            17 => new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key."),
            1 or 13 => new UnauthorizedAccessException("Access to the storage was denied."),
            _ => new IOException("The storage could not publish the object.", error)
        };

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        internal struct Statx
        {
            [FieldOffset(28)] internal ushort Mode;
            [FieldOffset(112)] internal long MtimeSeconds;
            [FieldOffset(120)] internal uint MtimeNanoseconds;
        }

        [DllImport("libc", EntryPoint = "open", SetLastError = true)] internal static extern int Open(string path, int flags);
        [DllImport("libc", EntryPoint = "openat", SetLastError = true)] internal static extern int OpenAt(SafeFileHandle directory, string path, int flags, uint mode);
        [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)] internal static extern int MkDirAt(SafeFileHandle directory, string path, uint mode);
        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)] internal static extern int UnlinkAt(SafeFileHandle directory, string path, int flags);
        [DllImport("libc", EntryPoint = "renameat", SetLastError = true)] internal static extern int RenameAt(SafeFileHandle oldDirectory, string oldPath, SafeFileHandle newDirectory, string newPath);
        [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)] internal static extern int RenameAt2(SafeFileHandle oldDirectory, string oldPath, SafeFileHandle newDirectory, string newPath, uint flags);
        [DllImport("libc", EntryPoint = "linkat", SetLastError = true)] internal static extern int LinkAt(SafeFileHandle oldDirectory, string oldPath, SafeFileHandle newDirectory, string newPath, int flags);
        [DllImport("libc", EntryPoint = "statx", SetLastError = true)] internal static extern int StatX(SafeFileHandle directory, string path, int flags, uint mask, out Statx status);
    }

    private static class Windows
    {
        internal static Exception MapError(int error) => error switch
        {
            2 or 3 => new StorageException(StorageFailureKind.NotFound, "The stored object does not exist."),
            5 or 32 or 1920 => new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed."),
            183 => new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key."),
            _ => new IOException("The storage could not be opened.", new Win32Exception(error))
        };

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
