using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using BackupPlatform.StorageProviders.Central;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Storage;

public static class StorageAreaMountedFolderReasons
{
    public const string NotDirectory = "not_directory";
    public const string Unreadable = "unreadable";
    public const string NotWritable = "not_writable";
    public const string ReadOnlyMount = "read_only_mount";
    public const string AlreadyUsed = "already_used";
    public const string OverlapsExisting = "overlaps_existing";
    public const string NotResponding = "not_responding";
}

public sealed record StorageAreaMountedFolderView(
    string Path,
    string? MountSource,
    long? TotalBytes,
    long? FreeBytes,
    bool Usable,
    string? UnusableReason,
    Guid? UsedByAreaId);

public sealed record StorageAreaMountProbeResult(
    bool IsDirectory,
    bool CanRead,
    bool CanWrite,
    long? TotalBytes,
    long? FreeBytes);

public sealed class StorageAreaMountedFolderDiscovery(
    IConfiguration configuration,
    IStorageAreaCatalog catalog,
    TimeProvider time,
    Func<string, bool, StorageAreaMountProbeResult>? probe = null)
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    public const int MaxConcurrentProbes = 4;

    private readonly object _cacheGate = new();
    private (DateTimeOffset ExpiresAt, IReadOnlyList<StorageAreaMountedFolderView> Items)? _cache;

    public async Task<IReadOnlyList<StorageAreaMountedFolderView>> ListAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        lock (_cacheGate)
        {
            if (_cache is { } cached && now < cached.ExpiresAt) return cached.Items;
        }
        if (!StorageAreaMountInfo.TryRead(configuration, out var lines, out var mountInfoPath))
            throw new StorageAreaMountInfoException($"Mount info file is missing at {mountInfoPath}.");
        var mounts = StorageAreaMountInfo.Parse(lines);
        var policy = new StorageAreaFolderPolicy(configuration);
        var items = await DiscoverFromLinesAsync(
            lines,
            path => policy.IsAllowed(path, mounts),
            catalog.Areas,
            probe ?? ProbeFilesystem,
            ProbeTimeout,
            MaxConcurrentProbes,
            time,
            cancellationToken).ConfigureAwait(false);
        lock (_cacheGate)
        {
            _cache = (now + CacheLifetime, items);
        }
        return items;
    }

    public static async Task<IReadOnlyList<StorageAreaMountedFolderView>> DiscoverFromLinesAsync(
        IEnumerable<string> mountInfoLines,
        Func<string, bool> isAllowedFolder,
        IReadOnlyList<StorageAreaEntry> existingAreas,
        Func<string, bool, StorageAreaMountProbeResult> probe,
        TimeSpan? probeTimeout = null,
        int maxConcurrency = 4,
        TimeProvider? time = null,
        CancellationToken cancellationToken = default)
    {
        var timeout = probeTimeout ?? ProbeTimeout;
        var clock = time ?? TimeProvider.System;
        var byMountPoint = StorageAreaMountInfo.Parse(mountInfoLines);
        var results = new List<StorageAreaMountedFolderView>();
        var tasks = new List<Task<StorageAreaMountedFolderView>>();
        using var semaphore = new SemaphoreSlim(maxConcurrency);

        foreach (var mount in byMountPoint.Values)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (!isAllowedFolder(mount.MountPoint)) continue;
            var existing = EvaluateExisting(mount, existingAreas);
            if (existing.Reason is not null)
            {
                results.Add(View(mount, new StorageAreaMountProbeResult(false, false, false, null, null), existing.Reason, existing.AreaId));
                continue;
            }
            tasks.Add(ProbeMountAsync(mount, existingAreas, probe, semaphore, timeout, clock, cancellationToken));
        }

        if (tasks.Count > 0) results.AddRange(await Task.WhenAll(tasks).ConfigureAwait(false));
        results.Sort((left, right) =>
        {
            var usableOrder = right.Usable.CompareTo(left.Usable);
            return usableOrder != 0 ? usableOrder : string.Compare(left.Path, right.Path, StringComparison.Ordinal);
        });
        return results;
    }
    private static async Task<StorageAreaMountedFolderView> ProbeMountAsync(
        StorageAreaMount mount,
        IReadOnlyList<StorageAreaEntry> existingAreas,
        Func<string, bool, StorageAreaMountProbeResult> probe,
        SemaphoreSlim semaphore,
        TimeSpan timeout,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var task = Task.Run(() => probe(mount.MountPoint, !mount.IsReadOnly), cancellationToken);
            var completed = await Task.WhenAny(task, Task.Delay(timeout, time, cancellationToken)).ConfigureAwait(false);
            if (completed != task) return View(mount, new(false, false, false, null, null), StorageAreaMountedFolderReasons.NotResponding, null);
            var (existingReason, areaId) = EvaluateExisting(mount, existingAreas);
            var probed = await task.ConfigureAwait(false);
            return View(mount, probed, existingReason ?? EvaluateProbe(mount, probed), areaId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return View(mount, new(false, false, false, null, null), StorageAreaMountedFolderReasons.NotResponding, null);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private static (string? Reason, Guid? AreaId) EvaluateExisting(
        StorageAreaMount mount, IReadOnlyList<StorageAreaEntry> existingAreas)
    {
        foreach (var area in existingAreas)
        {
            var areaRoot = StorageAreaMountInfo.TrimTrailingSeparator(area.RootDirectory);
            if (string.Equals(mount.MountPoint, areaRoot, StringComparison.Ordinal))
                return (StorageAreaMountedFolderReasons.AlreadyUsed, area.Id);
            if (StorageRootPath.Overlaps(mount.MountPoint, areaRoot))
                return (StorageAreaMountedFolderReasons.OverlapsExisting, area.Id);
        }
        return (null, null);
    }

    private static string? EvaluateProbe(StorageAreaMount mount, StorageAreaMountProbeResult probed)
    {
        if (!probed.IsDirectory) return StorageAreaMountedFolderReasons.NotDirectory;
        if (mount.IsReadOnly) return StorageAreaMountedFolderReasons.ReadOnlyMount;
        if (!probed.CanRead) return StorageAreaMountedFolderReasons.Unreadable;
        if (!probed.CanWrite) return StorageAreaMountedFolderReasons.NotWritable;
        return null;
    }

    private static StorageAreaMountedFolderView View(
        StorageAreaMount mount, StorageAreaMountProbeResult probed, string? reason, Guid? usedByAreaId) =>
        new(mount.MountPoint,
            string.IsNullOrWhiteSpace(mount.Source) ? null : mount.Source,
            probed.TotalBytes,
            probed.FreeBytes,
            reason is null,
            reason,
            usedByAreaId);

    public static StorageAreaMountProbeResult ProbeFilesystem(string mountPoint, bool checkWrite)
    {
        if (!Directory.Exists(mountPoint)) return new(false, false, false, null, null);
        long? totalBytes = null;
        long? freeBytes = null;
        try
        {
            var capacity = FileSystemCapacity.Query(mountPoint);
            totalBytes = capacity.TotalBytes;
            freeBytes = capacity.FreeBytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            totalBytes = null;
            freeBytes = null;
        }
        var canRead = StorageAreaRoot.CanRead(mountPoint);
        var canWrite = checkWrite && canRead && StorageAreaRoot.CanWrite(mountPoint);
        return new(true, canRead, canWrite, totalBytes, freeBytes);
    }
}
