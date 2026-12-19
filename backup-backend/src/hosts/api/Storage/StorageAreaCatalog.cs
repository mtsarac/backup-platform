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

public sealed class StorageAreaCatalog(
    DbContextOptions<PlatformDbContext> options,
    StorageAreaCatalogOptions settings)
{
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private volatile StorageAreaSnapshot _snapshot = StorageAreaSnapshot.Empty;
    private volatile bool _loaded;

    public TimeSpan RefreshInterval => settings.RefreshInterval;

    public IReadOnlyList<StorageAreaEntry> Areas => _snapshot.Areas;

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return;
        await RefreshAsync(cancellationToken);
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
                .Select(area => new StorageAreaEntry(
                    area.Id, area.Name, area.RootDirectory, area.VolumeIdentity, area.ReservedFreeBytes,
                    area.Enabled, area.MountCheckRequired, area.MountSource, area.CreatedAt, area.UpdatedAt))
                .ToListAsync(cancellationToken);
            _snapshot = new StorageAreaSnapshot(areas);
            _loaded = true;
        }
        finally
        {
            _refresh.Release();
        }
    }
}

public sealed record StorageAreaSnapshot(IReadOnlyList<StorageAreaEntry> Areas)
{
    public static readonly StorageAreaSnapshot Empty = new([]);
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
