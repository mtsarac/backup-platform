using System.Text.RegularExpressions;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.Central;

/// <summary>
/// Opt-in check that the central storage root is a real mount and, for a containerised writer, still the mount the host has now.
/// It reads only mountinfo files, never the storage itself, so a hung network file system cannot block it beyond <see cref="ReadTimeout"/>.
/// <list type="bullet">
/// <item><description>Host process (agent): the root must be a mount point in its own mountinfo. A mount that disappears fails the next operation.</description></item>
/// <item><description>Container (API): the root must be a mount point, and its device, file system type and source must equal the host mount named by
/// <c>hostMountPoint</c> in the host mountinfo file bound into the container. A host unmount, or a remount that left the container bind on the old
/// file system, fails the operation.</description></item>
/// </list>
/// Not covered: the check runs before each operation, not during one, so a mount lost mid-upload is only caught by the next call. The host
/// mountinfo file must be the init namespace's; a file equal to the container's own view is rejected, any other substitute is not detected.
/// </summary>
public sealed partial class CentralMountGuard
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly string _root;
    private readonly string? _hostMountInfoPath;
    private readonly string? _hostMountPoint;
    private readonly string _selfMountInfoPath;

    public CentralMountGuard(string rootDirectory, string? hostMountInfoPath = null, string? hostMountPoint = null, string selfMountInfoPath = "/proc/self/mountinfo")
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        if ((hostMountInfoPath is null) != (hostMountPoint is null))
            throw new ArgumentException("The host mountinfo path and the host mount point are given together or not at all.");
        _root = Normalize(rootDirectory);
        _hostMountInfoPath = hostMountInfoPath;
        _hostMountPoint = hostMountPoint is null ? null : Normalize(hostMountPoint);
        _selfMountInfoPath = selfMountInfoPath;
    }

    /// <exception cref="StorageException"><see cref="StorageFailureKind.InvalidConfiguration"/> when the mount is missing, unreadable or stale.</exception>
    public void EnsureMounted()
    {
        var self = Read(_selfMountInfoPath);
        var own = Find(self, _root) ?? throw Unavailable("The central storage root is not a mount point.");
        if (_hostMountInfoPath is null) return;

        var hostText = Read(_hostMountInfoPath);
        if (hostText == self) throw Unavailable("The host mountinfo file is this process's own view, not the host's.");
        var host = Find(hostText, _hostMountPoint!) ?? throw Unavailable("The host no longer has the central storage mounted.");
        if (own.Device != host.Device || own.FsType != host.FsType || own.Source != host.Source)
            throw Unavailable("The central storage mount differs from the host's mount; restart the service.");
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

    internal sealed record MountEntry(string Device, string FsType, string Source);

    /// <summary>The last entry for <paramref name="mountPoint"/>: a later mount hides an earlier one.</summary>
    internal static MountEntry? Find(string mountInfo, string mountPoint)
    {
        MountEntry? found = null;
        foreach (var line in mountInfo.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-", 6);
            if (separator < 0 || fields.Length < separator + 3 || Unescape(fields[4]) != mountPoint) continue;
            found = new MountEntry(fields[2], fields[separator + 1], Unescape(fields[separator + 2]));
        }

        return found;
    }

    private static string Unescape(string field) => Octal().Replace(field, match => ((char)Convert.ToInt32(match.Groups[1].Value, 8)).ToString());

    [GeneratedRegex(@"\\([0-7]{3})")]
    private static partial Regex Octal();
}
