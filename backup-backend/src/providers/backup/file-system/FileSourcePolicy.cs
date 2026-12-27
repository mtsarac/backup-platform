using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.BackupProviders.FileSystem;

public sealed record FileSourceStat(long SizeBytes, DateTimeOffset LastWriteTimeUtc, UnixFileMode? UnixMode);

public sealed class FileSourcePolicy
{
    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
    private static readonly int NoFollow = Arm ? 0x8000 : 0x20000;
    private static readonly int DirectoryFlag = Arm ? 0x4000 : 0x10000;
    private static readonly int DirectoryFlags = DirectoryFlag | NoFollow | 0x80000;
    private const int ReadOnlyFlags = 0 | 0x800 | 0x80000;
    private const int AtSymlinkNoFollow = 0x100;
    private const int AtEmptyPath = 0x1000;
    private const int StatxType = 0x1 | 0x40 | 0x200;
    private const int RegularMode = 0x8000;
    private const int DirectoryMode = 0x4000;
    private const int CreateNewWrite = 0x40 | 0x80 | 0x800 | 0x80000 | 1;

    private readonly IReadOnlyList<string> _excluded;
    private readonly HashSet<(long Dev, long Ino)> _identities;

    public FileSourcePolicy(IReadOnlyList<string>? excluded)
    {
        _excluded = excluded ?? [];
        _identities = OperatingSystem.IsWindows() ? [] : IdentitiesOf(Expand(_excluded));
    }

    public static FileSourcePolicy For(FileSystemRoot root) => new(root.ExcludedPaths);

    public bool IsAllowed(string fullPath)
    {
        var resolved = FileSourceBrowser.RealPath(fullPath);
        if (IsTextExcluded(resolved)) return false;
        if (OperatingSystem.IsWindows() || _identities.Count == 0) return true;
        var identities = IdentitiesOf([resolved]);
        return identities.All(identity => !_identities.Contains(identity));
    }

    public bool IsTextExcluded(string fullPath)
    {
        var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        foreach (var entry in _excluded)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (entry.EndsWith('*'))
            {
                if (candidate.StartsWith(entry[..^1], comparison)) return true;
                continue;
            }
            var blocked = Path.TrimEndingDirectorySeparator(FileSourceBrowser.RealPath(entry));
            if (candidate.Equals(blocked, comparison) || candidate.StartsWith(blocked + Path.DirectorySeparatorChar, comparison))
                return true;
        }
        return false;
    }

    public (FileStream Stream, FileSourceStat Stat) OpenRead(string fullPath) =>
        OperatingSystem.IsWindows() ? OpenReadWindows(fullPath) : OpenReadLinux(fullPath);

    public bool CanWriteDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return false;
        if (OperatingSystem.IsWindows())
        {
            using var handle = Windows.Open(directory, 0x2, 0x7, 3, 0x02000000 | 0x00200000);
            return !handle.IsInvalid;
        }
        var probe = Path.Combine(directory, ".bp-write-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var handle = Unix.Wrap(Unix.Open(probe, CreateNewWrite, 384));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(probe); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static FileSourceStat StatHandle(SafeFileHandle handle)
    {
        var opened = StatAt(handle, "", AtEmptyPath);
        RequireRegular(opened);
        return StatOf(opened);
    }

    private (FileStream Stream, FileSourceStat Stat) OpenReadLinux(string fullPath)
    {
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
            var entry = StatAt(current, name, AtSymlinkNoFollow);
            RequireRegular(entry);
            prefix += "/" + name;
            if (IsTextExcluded(prefix) || _identities.Contains(Identity(entry)))
                throw new UnauthorizedAccessException("The path is excluded from the file source.");
            var descriptor = Unix.OpenAt(current, name, ReadOnlyFlags, 0);
            var handle = Unix.Wrap(descriptor);
            try
            {
                var opened = StatAt(handle, "", AtEmptyPath);
                RequireRegular(opened);
                if (_identities.Contains(Identity(opened)))
                    throw new UnauthorizedAccessException("The path is excluded from the file source.");
                return (new FileStream(handle, FileAccess.Read, 1, isAsync: false), StatOf(opened));
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        finally { current.Dispose(); }
    }

    private (FileStream Stream, FileSourceStat Stat) OpenReadWindows(string fullPath)
    {
        var path = Path.GetFullPath(fullPath);
        if (IsTextExcluded(path)) throw new UnauthorizedAccessException("The path is excluded from the file source.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            return (stream, new FileSourceStat(stream.Length, File.GetLastWriteTimeUtc(path), null));
        }
        catch
        {
            stream.Dispose();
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
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf)) continue;
            foreach (var match in Directory.EnumerateDirectories(parent, leaf + "*"))
                yield return match;
        }
    }

    private static HashSet<(long Dev, long Ino)> IdentitiesOf(IEnumerable<string> paths)
    {
        var result = new HashSet<(long, long)>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            SafeFileHandle? current = null;
            try
            {
                current = Unix.Wrap(Unix.Open("/", DirectoryFlags, 0));
                var full = Path.GetFullPath(path);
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
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally { current?.Dispose(); }
        }
        return result;
    }

    private static Unix.Statx StatAt(SafeFileHandle directory, string name, int flags)
    {
        if (Unix.StatX(directory, name, flags, StatxType, out var status) != 0)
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
            throw new UnauthorizedAccessException("Only regular files can be read from a file source.");
    }

    private static (long Dev, long Ino) Identity(Unix.Statx status) => (((long)status.DevMajor << 32) | status.DevMinor, status.Ino);

    private static FileSourceStat StatOf(Unix.Statx status) => new(
        status.Size,
        DateTimeOffset.FromUnixTimeSeconds(status.MtimeSeconds).AddTicks(status.MtimeNanoseconds / 100),
        (UnixFileMode)(status.Mode & 0x777));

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
    }

    private static class Windows
    {
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle Open(string path, uint desiredAccess, uint shareMode, uint creationDisposition, uint flags);
    }
}
