using BackupPlatform.Api.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

public sealed class StorageAreaCatalogOptions
{
    public const int DefaultRefreshSeconds = 60;
    public const int MaximumRefreshSeconds = 3600;

    public int CatalogRefreshSeconds { get; set; } = DefaultRefreshSeconds;

    public TimeSpan RefreshInterval => TimeSpan.FromSeconds(CatalogRefreshSeconds);

    public void ThrowIfInvalid()
    {
        if (CatalogRefreshSeconds is < 1 or > MaximumRefreshSeconds)
            throw new InvalidOperationException($"Storage:Areas:CatalogRefreshSeconds must be between 1 and {MaximumRefreshSeconds}.");
    }
}

public interface IStorageAreaCatalog
{
    IReadOnlyList<StorageAreaEntry> Areas { get; }
    Task EnsureLoadedAsync(CancellationToken cancellationToken);
    IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds { get; }
    bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area);
    bool IsAvailable(Guid areaId);
    int WorkspaceCount(Guid areaId);
}

public sealed class StorageAreaCatalog(
    DbContextOptions<PlatformDbContext> options,
    StorageAreaCatalogOptions settings) : IStorageAreaCatalog
{
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly Lock _loadGate = new();
    private readonly TaskCompletionSource _listPublished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _load;
    private volatile StorageAreaSnapshot _snapshot = StorageAreaSnapshot.Empty;
    private volatile bool _loaded;

    public TimeSpan RefreshInterval => settings.RefreshInterval;

    public IReadOnlyList<StorageAreaEntry> Areas => _snapshot.Areas;

    public bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area)
    {
        if (_snapshot.WorkspaceAreaIds.TryGetValue(workspaceId, out var areaId)
            && _snapshot.AreasById.TryGetValue(areaId, out var found))
        {
            area = found;
            return true;
        }
        area = null!;
        return false;
    }

    public bool IsAvailable(Guid areaId) => _snapshot.AvailableAreaIds.Contains(areaId);

    public IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds => _snapshot.WorkspaceAreaIds;
    public int WorkspaceCount(Guid areaId) => _snapshot.WorkspaceAreaIds.Count(pair => pair.Value == areaId);

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return;
        Task load;
        lock (_loadGate) load = _load ??= RefreshAsync(CancellationToken.None);
        try
        {
            var completed = await Task.WhenAny(load, _listPublished.Task).WaitAsync(cancellationToken);
            if (completed == _listPublished.Task && _loaded) return;
            await load;
            if (!_loaded) throw new InvalidOperationException("The storage area list did not load.");
        }
        catch
        {
            lock (_loadGate)
            {
                if (ReferenceEquals(_load, load) && load.IsCompleted) _load = null;
            }
            throw;
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            var areas = await context.StorageAreas.AsNoTracking()
                .OrderBy(area => area.Name)
                .ThenBy(area => area.Id)
                .ToListAsync(cancellationToken);
            var bindings = await context.WorkspaceStorageBindings.AsNoTracking()
                .Select(binding => new { binding.TenantId, binding.StorageAreaId })
                .ToListAsync(cancellationToken);
            var entries = areas.Select(area => area.ToEntry()).ToList();
            _snapshot = new StorageAreaSnapshot(
                entries,
                bindings.ToDictionary(binding => binding.TenantId.Value, binding => binding.StorageAreaId),
                _snapshot.AvailableAreaIds);
            _loaded = true;
            _listPublished.TrySetResult();
            _snapshot = _snapshot with { AvailableAreaIds = entries.Where(CanServe).Select(area => area.Id).ToHashSet() };
        }
        finally
        {
            _refresh.Release();
        }
    }

    private static bool CanServe(StorageAreaEntry area)
    {
        if (StorageAreaRoot.Inspect(area.RootDirectory).Failure is not null) return false;
        if (!area.MountCheckRequired) return true;
        var mount = PhysicalVolumeIdentity.FindMountAt(area.RootDirectory);
        return mount is not null
            && PhysicalVolumeIdentity.IsMountPoint(mount, area.RootDirectory)
            && string.Equals(mount.Source, area.MountSource, StringComparison.Ordinal);
    }
}

public sealed record StorageAreaSnapshot(
    IReadOnlyList<StorageAreaEntry> Areas,
    IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds,
    IReadOnlySet<Guid> AvailableAreaIds)
{
    public static readonly StorageAreaSnapshot Empty = new([], new Dictionary<Guid, Guid>(), new HashSet<Guid>());

    public IReadOnlyDictionary<Guid, StorageAreaEntry> AreasById { get; } = Areas.ToDictionary(area => area.Id);
}

public sealed class StorageAreaCatalogRefreshService(
    StorageAreaCatalog catalog, ILogger<StorageAreaCatalogRefreshService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RefreshAsync(stoppingToken);
        using var timer = new PeriodicTimer(catalog.RefreshInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RefreshAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await catalog.RefreshAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Storage area catalog refresh failed ({ExceptionType}).", exception.GetType().Name);
        }
    }
}
