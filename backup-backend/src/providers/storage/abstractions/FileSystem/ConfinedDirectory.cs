using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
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
                var volume = Path.GetPathRoot(directory._root)!;
                directory._handles.Add(Windows.OpenRoot(volume));
                var segments = directory._root[volume.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                for (var index = 0; index < segments.Length; index++)
                {
                    directory.WalkWindows(segments[index], create: false, fullAccess: index == segments.Length - 1);
                }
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
        return new FileStream(handle, access, 1, isAsync: OperatingSystem.IsWindows());
    }

    public SafeFileHandle OpenFile(string name, FileMode mode, FileAccess access)
    {
        if (OperatingSystem.IsWindows())
        {
            return OpenWindowsFile(name, mode, access);
        }

        var flags = (access == FileAccess.Read ? 0 : access == FileAccess.Write ? WriteFlag : ReadWriteFlag) | NoFollow | 0x80000;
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
            var status = Windows.OpenEntry(Current, name, out var entry);
            if (status is Windows.ObjectNameNotFound or Windows.ObjectPathNotFound)
            {
                return EntryKind.Missing;
            }

            if (status < 0)
            {
                throw Windows.MapStatus(status);
            }

            using (entry)
            {
                var attributes = Windows.Attributes(entry);
                if ((attributes & Windows.ReparsePointAttribute) != 0)
                {
                    return EntryKind.Reparse;
                }

                return (attributes & Windows.DirectoryAttribute) != 0 ? EntryKind.Directory : EntryKind.File;
            }
        }

        if (Unix.StatX(Current, name, 0x100, 0x1, out var statusInfo) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 2)
            {
                return EntryKind.Missing;
            }

            throw Unix.MapError(error);
        }

        return (statusInfo.Mode & 0xf000) switch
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
            var status = Windows.OpenForDelete(Current, temporaryName, out var source);
            if (status < 0)
            {
                throw Windows.MapStatus(status);
            }

            using (source)
            {
                Windows.RequireRegularFile(source);
                Windows.Rename(source, Current, finalName, replace);
            }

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
                Windows.Delete(Current, name);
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

    public DateTime GetLastWriteTimeUtc(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            var openStatus = Windows.OpenForAttributes(Current, name, out var handle);
            if (openStatus < 0)
            {
                throw Windows.MapStatus(openStatus);
            }

            using (handle)
            {
                Windows.RequireRegularFile(handle);
                return Windows.LastWriteTime(handle);
            }
        }

        if (Unix.StatX(Current, name, 0x100, 0x40, out var status) != 0)
        {
            throw Unix.MapError(Marshal.GetLastPInvokeError());
        }

        return DateTimeOffset.FromUnixTimeSeconds(status.MtimeSeconds).AddTicks(status.MtimeNanoseconds / 100).UtcDateTime;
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
                WalkWindows(segment, create, fullAccess: true);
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
            ThrowIfSymlink(parent, segment, error);
            if (error != 2 || !create)
            {
                throw Unix.MapWalkError(error);
            }

            if (Unix.MkDirAt(parent, segment, 448) != 0)
            {
                var createError = Marshal.GetLastPInvokeError();
                if (createError != 17) throw Unix.MapWalkError(createError);
                if (Unix.IsSymlink(parent, segment)) throw Unix.LinkError();
            }

            descriptor = Unix.OpenAt(parent, segment, DirectoryFlags, 0);
            if (descriptor < 0)
            {
                var reopenError = Marshal.GetLastPInvokeError();
                ThrowIfSymlink(parent, segment, reopenError);
                throw Unix.MapWalkError(reopenError);
            }
        }

        _handles.Add(Unix.Wrap(descriptor));
    }

    private static void ThrowIfSymlink(SafeFileHandle parent, string segment, int error)
    {
        if (error == 20 && Unix.IsSymlink(parent, segment))
        {
            throw Unix.LinkError();
        }
    }

    private void WalkWindows(string segment, bool create, bool fullAccess)
    {
        var status = Windows.OpenDirectory(Current, segment, create, fullAccess, out var handle);
        if (status < 0)
        {
            throw Windows.MapStatus(status);
        }

        try
        {
            if ((Windows.Attributes(handle) & Windows.ReparsePointAttribute) != 0)
            {
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");
            }

            _handles.Add(handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private SafeFileHandle OpenWindowsFile(string name, FileMode mode, FileAccess access)
    {
        var creation = mode switch
        {
            FileMode.CreateNew => Windows.FileCreate,
            FileMode.OpenOrCreate => Windows.FileOpenIf,
            _ => Windows.FileOpen
        };
        var desired = access switch
        {
            FileAccess.Read => Windows.GenericRead,
            FileAccess.Write => Windows.GenericWrite,
            _ => Windows.GenericReadWrite
        };
        var status = Windows.Create(Current, name, desired | Windows.FileReadAttributes, creation, Windows.FileNonDirectoryFile | Windows.FileOpenReparsePoint, Windows.ShareNone, out var handle);
        if (status < 0)
        {
            throw Windows.MapStatus(status);
        }

        try
        {
            Windows.RequireRegularFile(handle);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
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
            1 or 13 or 40 => LinkError(),
            _ => new IOException("The storage could not be opened.", error)
        };

        internal static bool IsSymlink(SafeFileHandle directory, string name) =>
            StatX(directory, name, 0x100, 0x1, out var status) == 0 && (status.Mode & 0xf000) == 0xa000;

        internal static Exception LinkError() =>
            new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");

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
        internal const uint ReparsePointAttribute = 0x400;
        internal const uint DirectoryAttribute = 0x10;
        internal const int ObjectNameNotFound = unchecked((int)0xC0000034);
        internal const int ObjectPathNotFound = unchecked((int)0xC000003A);

        private const uint ObjCaseInsensitive = 0x40;
        private const uint ObjDontReparse = 0x1000;
        internal const uint Synchronize = 0x00100000;
        internal const uint FileReadAttributes = 0x80;
        private const uint FileWriteAttributes = 0x100;
        private const uint FileTraverse = 0x20;
        private const uint FileListDirectory = 0x1;
        private const uint FileAddFile = 0x2;
        private const uint FileAddSubdirectory = 0x4;
        private const uint FileDeleteChild = 0x40;
        private const uint TraverseAccess = FileListDirectory | FileTraverse | FileReadAttributes | Synchronize;
        private const uint DirectoryAccess = TraverseAccess | FileWriteAttributes | FileAddFile | FileAddSubdirectory | FileDeleteChild;
        internal const uint DeleteAccess = 0x10000;
        internal const uint GenericRead = 0x80000000;
        internal const uint GenericWrite = 0x40000000;
        internal const uint GenericReadWrite = 0xC0000000;
        internal const uint ShareAll = 0x7;
        internal const uint ShareNone = 0;
        internal const uint FileOpen = 1;
        internal const uint FileCreate = 2;
        internal const uint FileOpenIf = 3;
        internal const uint FileDirectoryFile = 0x1;
        internal const uint FileNonDirectoryFile = 0x40;
        internal const uint FileOpenReparsePoint = 0x00200000;
        internal const uint BackupSemantics = 0x02000000;
        internal const uint OpenExisting = 3;

        private const int FileBasicInfoClass = 0;
        private const int FileRenameInformation = 10;
        private const int FileDispositionInfoClass = 4;
        private const int FileAttributeTagInfoClass = 9;

        private const int ObjectNameCollision = unchecked((int)0xC0000035);
        private const int AccessDenied = unchecked((int)0xC0000022);
        private const int SharingViolation = unchecked((int)0xC0000043);
        private const int ReparsePointEncountered = unchecked((int)0xC000050B);
        private const int NotADirectory = unchecked((int)0xC0000103);
        private const int FileIsADirectory = unchecked((int)0xC00000BA);

        internal static SafeFileHandle OpenRoot(string path)
        {
            var handle = CreateFile(path, TraverseAccess, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                throw MapError(Marshal.GetLastPInvokeError());
            }

            return handle;
        }

        internal static int OpenDirectory(SafeFileHandle parent, string name, bool create, bool fullAccess, out SafeFileHandle handle) =>
            Create(parent, name, fullAccess ? DirectoryAccess : TraverseAccess, create ? FileOpenIf : FileOpen, FileDirectoryFile | FileOpenReparsePoint, ShareAll, out handle);

        internal static int OpenEntry(SafeFileHandle parent, string name, out SafeFileHandle handle)
        {
            var status = Create(parent, name, FileReadAttributes | Synchronize, FileOpen, FileNonDirectoryFile | FileOpenReparsePoint, ShareAll, out handle);
            if (status != FileIsADirectory)
            {
                return status;
            }

            handle.Dispose();
            return Create(parent, name, FileReadAttributes | Synchronize, FileOpen, FileDirectoryFile | FileOpenReparsePoint, ShareAll, out handle);
        }

        internal static int OpenForDelete(SafeFileHandle parent, string name, out SafeFileHandle handle) =>
            Create(parent, name, DeleteAccess | FileReadAttributes | Synchronize, FileOpen, FileNonDirectoryFile | FileOpenReparsePoint, ShareAll, out handle);

        internal static int OpenForAttributes(SafeFileHandle parent, string name, out SafeFileHandle handle) =>
            Create(parent, name, FileReadAttributes | Synchronize, FileOpen, FileNonDirectoryFile | FileOpenReparsePoint, ShareAll, out handle);

        internal static uint Attributes(SafeFileHandle handle)
        {
            if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FileAttributeTagInfo info, (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
            {
                throw MapError(Marshal.GetLastPInvokeError());
            }

            return info.FileAttributes;
        }

        internal static void RequireRegularFile(SafeFileHandle handle)
        {
            var attributes = Attributes(handle);
            if ((attributes & ReparsePointAttribute) != 0)
            {
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");
            }

            if ((attributes & DirectoryAttribute) != 0)
            {
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage location is not a regular file.");
            }
        }

        internal static void Rename(SafeFileHandle source, SafeFileHandle destination, string finalName, bool replace)
        {
            var name = Encoding.Unicode.GetBytes(finalName);
            var rootOffset = Marshal.OffsetOf<FileRenameHeader>(nameof(FileRenameHeader.RootDirectory)).ToInt32();
            var lengthOffset = Marshal.OffsetOf<FileRenameHeader>(nameof(FileRenameHeader.FileNameLength)).ToInt32();
            var nameOffset = lengthOffset + sizeof(uint);
            var buffer = Marshal.AllocHGlobal(nameOffset + name.Length);
            try
            {
                Marshal.WriteInt32(buffer, 0, replace ? 1 : 0);
                Marshal.WriteIntPtr(buffer, rootOffset, destination.DangerousGetHandle());
                Marshal.WriteInt32(buffer, lengthOffset, name.Length);
                Marshal.Copy(name, 0, buffer + nameOffset, name.Length);
                var status = NtSetInformationFile(source, out _, buffer, (uint)(nameOffset + name.Length), FileRenameInformation);
                if (status < 0)
                {
                    throw MapRenameStatus(status);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        internal static void Delete(SafeFileHandle parent, string name)
        {
            var status = OpenForDelete(parent, name, out var handle);
            if (status is ObjectNameNotFound or ObjectPathNotFound)
            {
                return;
            }

            if (status < 0)
            {
                throw MapStatus(status);
            }

            using (handle)
            {
                RequireRegularFile(handle);
                var buffer = Marshal.AllocHGlobal(1);
                try
                {
                    Marshal.WriteByte(buffer, 0, 1);
                    if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, buffer, 1))
                    {
                        throw MapPublishError(Marshal.GetLastPInvokeError());
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        internal static DateTime LastWriteTime(SafeFileHandle handle)
        {
            if (!GetFileInformationByHandleEx(handle, FileBasicInfoClass, out FileBasicInfo info, (uint)Marshal.SizeOf<FileBasicInfo>()))
            {
                throw MapError(Marshal.GetLastPInvokeError());
            }

            return DateTime.FromFileTimeUtc(info.LastWriteTime);
        }

        internal static Exception MapError(int error) => error switch
        {
            2 or 3 => new StorageException(StorageFailureKind.NotFound, "The stored object does not exist."),
            5 or 32 or 1920 => new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed."),
            183 => new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key."),
            _ => new IOException("The storage could not be opened.", new Win32Exception(error))
        };

        internal static Exception MapStatus(int status) => status switch
        {
            ObjectNameNotFound or ObjectPathNotFound => new StorageException(StorageFailureKind.NotFound, "The stored object does not exist."),
            AccessDenied or SharingViolation or ReparsePointEncountered => new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed."),
            ObjectNameCollision => new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key."),
            NotADirectory or FileIsADirectory => new StorageException(StorageFailureKind.AccessDenied, "The storage location is not a regular file."),
            _ => new IOException("The storage could not be opened.", status)
        };

        internal static Exception MapRenameStatus(int status) => status switch
        {
            ObjectNameCollision => new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key."),
            AccessDenied => new UnauthorizedAccessException("Access to the storage was denied."),
            ObjectNameNotFound or ObjectPathNotFound => new StorageException(StorageFailureKind.NotFound, "The stored object does not exist."),
            _ => new IOException("The storage could not publish the object.", status)
        };

        private static Exception MapPublishError(int error) => error switch
        {
            183 => new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key."),
            5 or 32 => new UnauthorizedAccessException("Access to the storage was denied."),
            _ => new IOException("The storage could not publish the object.", new Win32Exception(error))
        };

        internal static int Create(SafeFileHandle parent, string name, uint access, uint disposition, uint options, uint share, out SafeFileHandle handle)
        {
            var nameBuffer = Marshal.StringToHGlobalUni(name);
            var nameInfo = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            try
            {
                Marshal.StructureToPtr(new UnicodeString
                {
                    Length = (ushort)(name.Length * 2),
                    MaximumLength = (ushort)(name.Length * 2 + 2),
                    Buffer = nameBuffer
                }, nameInfo, false);
                var attributes = new ObjectAttributes
                {
                    Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
                    RootDirectory = parent.DangerousGetHandle(),
                    ObjectName = nameInfo,
                    Attributes = ObjCaseInsensitive | ObjDontReparse
                };
                return NtCreateFile(out handle, access, ref attributes, out _, IntPtr.Zero, 0, share, disposition, options, IntPtr.Zero, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(nameInfo);
                Marshal.FreeHGlobal(nameBuffer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes
        {
            public uint Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatusBlock
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileRenameHeader
        {
            public uint ReplaceIfExists;
            public IntPtr RootDirectory;
            public uint FileNameLength;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileAttributeTagInfo
        {
            public uint FileAttributes;
            public uint ReparseTag;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileBasicInfo
        {
            public long CreationTime;
            public long LastAccessTime;
            public long LastWriteTime;
            public long ChangeTime;
            public uint FileAttributes;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtCreateFile(out SafeFileHandle handle, uint desiredAccess, ref ObjectAttributes attributes, out IoStatusBlock ioStatus, IntPtr allocationSize, uint fileAttributes, uint shareAccess, uint createDisposition, uint createOptions, IntPtr eaBuffer, uint eaLength);

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr buffer, uint length);

        [DllImport("ntdll.dll")]
        private static extern int NtSetInformationFile(SafeFileHandle handle, out IoStatusBlock ioStatus, IntPtr buffer, uint length, int informationClass);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileAttributeTagInfo information, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, out FileBasicInfo information, uint length);
    }
}
