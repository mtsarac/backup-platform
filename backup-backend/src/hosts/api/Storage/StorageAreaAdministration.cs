using BackupPlatform.Api.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Central;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Api.Storage;

public enum StorageAreaOutcome
{
    Created,
    InvalidRequest,
    InvalidPath,
    PathNotDirectory,
    PathNotWritable,
    PathOverlaps,
    NameTaken,
    RootTaken,
    MountMismatch
}

public sealed record StorageAreaCreation(StorageAreaOutcome Outcome, StorageAreaEntry? Area = null, string? Field = null, string? Code = null);

public sealed record StorageAreaCapacityView(
    long? TotalBytes, long? UsedBytes, long? FreeBytes, long AllocatableBytes, string Status, bool Available,
    string? UnavailableReason = null, string? Diagnostic = null);

public sealed record StorageAreaView(
    Guid Id, string Name, string RootDirectory, string VolumeIdentity, long? ReservedFreeBytes, bool Enabled,
    bool MountCheckRequired, string? MountSource, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, StorageAreaCapacityView Capacity);

public sealed class StorageAreaAdministrationService(
    DbContextOptions<PlatformDbContext> options,
    StorageAreaCatalog catalog,
    CentralStorageCapacityClient capacity,
    TimeProvider time,
    ILogger<StorageAreaAdministrationService> logger)
{
    private const long StorageAreaWriteLockKey = 916_001;

    public async Task<StorageAreaCreation> CreateAsync(
        string? name, string? rootDirectory, long? reservedFreeBytes, bool? enabled, bool? mountRequired, string? mountSource,
        UserId actor, CancellationToken cancellationToken)
    {
        if (reservedFreeBytes is < 0)
            return new(StorageAreaOutcome.InvalidRequest, Field: "reservedFreeBytes", Code: "invalid_value");
        if (mountRequired == true && string.IsNullOrWhiteSpace(mountSource))
            return new(StorageAreaOutcome.InvalidRequest, Field: "mountSource", Code: "required");
        if (mountRequired != true && !string.IsNullOrWhiteSpace(mountSource))
            return new(StorageAreaOutcome.InvalidRequest, Field: "mountSource", Code: "unexpected");

        string display;
        string normalized;
        try
        {
            (display, normalized) = StorageArea.Names(name);
        }
        catch (ArgumentException)
        {
            return new(StorageAreaOutcome.InvalidRequest, Field: "name", Code: "invalid_value");
        }

        var inspected = StorageAreaRoot.Inspect(rootDirectory);
        if (inspected.Failure is { } failure)
            return new(failure, Field: "rootDirectory");
        var root = inspected.Canonical;

        var required = mountRequired == true;
        if (required)
        {
            var mount = PhysicalVolumeIdentity.FindMountAt(root);
            if (mount is null || !PhysicalVolumeIdentity.IsMountPoint(mount, root)
                || !string.Equals(mount.Source, mountSource, StringComparison.Ordinal))
                return new(StorageAreaOutcome.MountMismatch, Field: "mountSource", Code: "mount_mismatch");
        }

        var now = time.GetUtcNow();
        var area = new StorageArea(Guid.NewGuid(), display, root, PhysicalVolumeIdentity.For(root), reservedFreeBytes,
            enabled ?? true, required, required ? mountSource : null, now);

        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({StorageAreaWriteLockKey})", cancellationToken);
        var existing = await context.StorageAreas.AsNoTracking()
            .Select(item => new { item.NormalizedName, item.RootDirectory })
            .ToListAsync(cancellationToken);
        if (existing.Any(item => item.RootDirectory == area.RootDirectory))
            return new(StorageAreaOutcome.RootTaken, Field: "rootDirectory", Code: "root_taken");
        if (existing.Any(item => item.NormalizedName == normalized))
            return new(StorageAreaOutcome.NameTaken, Field: "name", Code: "name_taken");
        if (existing.Any(item => StorageRootPath.Overlaps(item.RootDirectory, area.RootDirectory)))
            return new(StorageAreaOutcome.PathOverlaps, Field: "rootDirectory", Code: "path_overlaps");

        context.StorageAreas.Add(area);
        context.RecordAudit(AuditEvent.Record(
            now, actor, AuditActorKind.PlatformAdmin, AuditActions.StorageAreaCreated, null,
            "storage_area", area.Id.ToString("D"),
            new Dictionary<string, object?> { ["name"] = area.Name, ["rootDirectory"] = area.RootDirectory }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            var constraint = ((PostgresException)exception.InnerException).ConstraintName;
            if (constraint == "ux_storage_areas_root") return new(StorageAreaOutcome.RootTaken, Field: "rootDirectory", Code: "root_taken");
            if (constraint == "ux_storage_areas_name") return new(StorageAreaOutcome.NameTaken, Field: "name", Code: "name_taken");
            throw;
        }
        await transaction.CommitAsync(cancellationToken);

        try
        {
            await catalog.RefreshAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Storage area catalog refresh after create failed ({ExceptionType}).", exception.GetType().Name);
        }
        return new(StorageAreaOutcome.Created, area.ToEntry());
    }

    public async Task<IReadOnlyList<StorageAreaView>> ListAsync(CancellationToken cancellationToken)
    {
        await catalog.EnsureLoadedAsync(cancellationToken);
        var areas = catalog.Areas;
        if (areas.Count == 0) return [];
        var capacities = CapacityByArea(areas);
        return areas.Select(area => ToView(area, capacities)).ToList();
    }

    public async Task<StorageAreaView> ViewAsync(StorageAreaEntry area, CancellationToken cancellationToken)
    {
        await catalog.EnsureLoadedAsync(cancellationToken);
        var areas = catalog.Areas.Any(item => item.Id == area.Id) ? catalog.Areas : [.. catalog.Areas, area];
        return ToView(area, CapacityByArea(areas));
    }

    private Dictionary<string, CentralAreaCapacity> CapacityByArea(IReadOnlyList<StorageAreaEntry> areas) =>
        capacity.ProbeVolumes(areas
                .Select(area => new CentralAreaRoot(area.Id.ToString("N"), area.RootDirectory, area.ReservedFreeBytes,
                    MountCheckRequired: area.MountCheckRequired, MountSource: area.MountSource))
                .ToList())
            .SelectMany(volume => volume.Areas)
            .GroupBy(area => area.AreaId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    private static StorageAreaView ToView(StorageAreaEntry area, IReadOnlyDictionary<string, CentralAreaCapacity> capacities)
    {
        var measured = capacities.GetValueOrDefault(area.Id.ToString("N"));
        var view = measured is null
            ? new StorageAreaCapacityView(null, null, null, 0, StorageCapacityStatus.CapacityUnavailable, false, StorageAreaUnavailableReason.Unreadable)
            : new StorageAreaCapacityView(measured.TotalBytes, measured.UsedBytes, measured.FreeBytes, measured.AllocatableBytes, measured.Status, measured.Available,
                measured.UnavailableReason, measured.Diagnostic);
        return new StorageAreaView(area.Id, area.Name, area.RootDirectory, area.VolumeIdentity, measured?.ReservedFreeBytes ?? area.ReservedFreeBytes,
            area.Enabled, area.MountCheckRequired, area.MountSource, area.CreatedAt, area.UpdatedAt, view);
    }
}
