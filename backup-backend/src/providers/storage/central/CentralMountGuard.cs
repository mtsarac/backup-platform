using System.Text.RegularExpressions;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.Central;

/// <summary>Checks the configured central mount before operations and across writes.</summary>
public sealed partial class CentralMountGuard
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly string _root;
    private readonly string? _hostMountInfoPath;
    private readonly string? _hostMountPoint;
    private readonly string _selfMountInfoPath;
    private readonly string? _expectedSource;
    private readonly string? _expectedFsType;
    private readonly string? _expectedUuid;
    private readonly string? _expectedMarker;
    private readonly string _uuidDirectory;

    public CentralMountGuard(string rootDirectory, string? hostMountInfoPath = null, string? hostMountPoint = null, string selfMountInfoPath = "/proc/self/mountinfo",
        string? expectedSource = null, string? expectedFsType = null, string? expectedUuid = null, string? expectedMarker = null,
        string uuidDirectory = "/dev/disk/by-uuid")
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        if ((hostMountInfoPath is null) != (hostMountPoint is null))
            throw new ArgumentException("The host mountinfo path and the host mount point are given together or not at all.");
        _root = Normalize(rootDirectory);
        _hostMountInfoPath = hostMountInfoPath;
        _hostMountPoint = hostMountPoint is null ? null : Normalize(hostMountPoint);
        _selfMountInfoPath = selfMountInfoPath;
        _expectedSource = expectedSource;
        _expectedFsType = expectedFsType;
        _expectedUuid = expectedUuid;
        _expectedMarker = expectedMarker;
        _uuidDirectory = uuidDirectory;
    }

    /// <exception cref="StorageException"><see cref="StorageFailureKind.InvalidConfiguration"/> when the mount is missing, unreadable or stale.</exception>
    public void EnsureMounted() => _ = GetMount();

    public Action BeginWrite()
    {
        var initial = GetMount();
        return () =>
        {
            var current = GetMount();
            if (current.MountId != initial.MountId || current.Device != initial.Device)
                throw Unavailable("The central storage mount changed during the write.");
        };
    }

    private MountEntry GetMount()
    {
        var self = Read(_selfMountInfoPath);
        var own = Find(self, _root) ?? throw Unavailable("The central storage root is not a mount point.");
        if ((_expectedSource is not null && own.Source != _expectedSource) ||
            (_expectedFsType is not null && own.FsType != _expectedFsType))
            throw Unavailable("The central storage mount does not match its expected source and filesystem type.");
        if (_expectedUuid is not null && ResolveUuid(own.Source) != ResolveUuid(Path.Combine(_uuidDirectory, _expectedUuid)))
            throw Unavailable("The central storage filesystem UUID does not match.");
        if (_expectedMarker is not null && ReadMarker().Trim() != _expectedMarker)
            throw Unavailable("The central storage marker does not match.");
        if (_hostMountInfoPath is not null)
        {
            var hostText = Read(_hostMountInfoPath);
            if (hostText == self) throw Unavailable("The host mountinfo file is this process's own view, not the host's.");
            var host = Find(hostText, _hostMountPoint!) ?? throw Unavailable("The host no longer has the central storage mounted.");
            if (own.Device != host.Device || own.FsType != host.FsType || own.Source != host.Source)
                throw Unavailable("The central storage mount differs from the host's mount; restart the service.");
        }
        return own;
    }

    private string ReadMarker()
    {
        try
        {
            var read = Task.Run(() =>
            {
                using var reader = new StreamReader(Path.Combine(_root, ".backup-platform-mount-id"));
                var buffer = new char[130];
                var count = reader.ReadBlock(buffer, 0, buffer.Length);
                if (count == buffer.Length) throw Unavailable("The central storage marker is too long.");
                return new string(buffer, 0, count);
            });
            if (!read.Wait(ReadTimeout)) throw Unavailable("Reading the central storage marker timed out.");
            return read.Result;
        }
        catch (AggregateException exception) when (exception.InnerException is StorageException storage)
        {
            throw storage;
        }
        catch (AggregateException exception) when (exception.InnerException is IOException or UnauthorizedAccessException)
        {
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The central storage marker cannot be read.", exception.InnerException);
        }
    }

    private static string ResolveUuid(string path)
    {
        try
        {
            var resolve = Task.Run(() => new FileInfo(path).ResolveLinkTarget(true)?.FullName ?? Path.GetFullPath(path));
            if (!resolve.Wait(ReadTimeout)) throw Unavailable("Resolving the central storage filesystem UUID timed out.");
            return resolve.Result;
        }
        catch (AggregateException exception) when (exception.InnerException is IOException or UnauthorizedAccessException)
        {
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The central storage filesystem UUID cannot be resolved.", exception.InnerException);
        }
    }

    private static StorageException Unavailable(string message) => new(StorageFailureKind.InvalidConfiguration, message);

    private static string Read(string path)
    {
        try
        {
            var read = Task.Run(() => File.ReadAllText(path));
            if (!read.Wait(ReadTimeout)) throw Unavailable("Reading the mount table timed out.");
            return read.Result;
        }
        catch (AggregateException exception) when (exception.InnerException is IOException or UnauthorizedAccessException)
        {
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The mount table cannot be read.", exception.InnerException);
        }
    }

    private static string Normalize(string path) => path.Length > 1 ? path.TrimEnd('/') : path;

    internal sealed record MountEntry(string MountId, string Device, string FsType, string Source);

    /// <summary>The last entry for <paramref name="mountPoint"/>: a later mount hides an earlier one.</summary>
    internal static MountEntry? Find(string mountInfo, string mountPoint)
    {
        MountEntry? found = null;
        foreach (var line in mountInfo.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-", 6);
            if (separator < 0 || fields.Length < separator + 3 || Unescape(fields[4]) != mountPoint) continue;
            found = new MountEntry(fields[0], fields[2], fields[separator + 1], Unescape(fields[separator + 2]));
        }

        return found;
    }

    private static string Unescape(string field) => Octal().Replace(field, match => ((char)Convert.ToInt32(match.Groups[1].Value, 8)).ToString());

    [GeneratedRegex(@"\\([0-7]{3})")]
    private static partial Regex Octal();
}
