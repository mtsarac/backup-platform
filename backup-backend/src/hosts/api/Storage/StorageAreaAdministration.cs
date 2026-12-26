using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Health;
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
    Updated,
    Deleted,
    InvalidRequest,
    InvalidPath,
    PathNotAllowed,
    PathNotDirectory,
    PathNotWritable,
    PathOverlaps,
    NameTaken,
    RootTaken,
    MountMismatch,
    AreaNotFound,
    AreaHasWorkspaces,
    AreaHasPendingMove
}

public sealed record StorageAreaCreation(StorageAreaOutcome Outcome, StorageAreaEntry? Area = null, string? Field = null, string? Code = null);

public sealed record StorageAreaEdit(
    string? Name, string? RootDirectory, long? ReservedFreeBytes, bool? Enabled,
    bool ClearReservedFreeBytes, bool MountCheckSpecified, bool? MountCheckRequired, string? MountSource);

public sealed record StorageAreaWorkspaceView(Guid Id, string Name);

public sealed record StorageAreaCapacityView(
    long? TotalBytes, long? UsedBytes, long? FreeBytes, long AllocatableBytes, string Status, bool Available,
    string? UnavailableReason = null, string? Diagnostic = null);

public sealed record StorageAreaView(
    Guid Id, string Name, string RootDirectory, string VolumeIdentity, long? ReservedFreeBytes, bool Enabled,
    bool MountCheckRequired, string? MountSource, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    int WorkspaceCount, bool Serving, StorageAreaCapacityView Capacity, DateTimeOffset? LastCheckedAt);
public sealed class StorageAreaAdministrationService(
    DbContextOptions<PlatformDbContext> options,
    StorageAreaCatalog catalog,
    StorageReadinessProbe readiness,
    TimeProvider time,
    StorageAreaFolderPolicy policy,
    IConfiguration configuration,
    ILogger<StorageAreaAdministrationService> logger)
{
    private const long StorageAreaWriteLockKey = StorageLocks.AreaWrite;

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

        if (string.IsNullOrWhiteSpace(rootDirectory) || rootDirectory.Contains('\0') || !Path.IsPathFullyQualified(rootDirectory))
            return new(StorageAreaOutcome.InvalidPath, Field: "rootDirectory");
        var mounts = policy.LoadMounts();
        if (!policy.IsAllowed(rootDirectory, mounts))
            return new(StorageAreaOutcome.PathNotAllowed, Field: "rootDirectory", Code: "path_not_allowed");
        var inspected = StorageAreaRoot.Inspect(rootDirectory);
        if (inspected.Failure is { } failure)
            return new(failure, Field: "rootDirectory");
        var root = inspected.Canonical;
        var required = mountRequired == true;
        if (required)
        {
            var mount = PhysicalVolumeIdentity.FindMountAt(root, StorageAreaMountInfo.PathFor(configuration));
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
            return UniqueFailure((PostgresException)exception.InnerException);
        }
        await transaction.CommitAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
        return new(StorageAreaOutcome.Created, area.ToEntry());
    }

    public async Task<StorageAreaCreation> UpdateAsync(
        Guid areaId, StorageAreaEdit edit, UserId actor, CancellationToken cancellationToken)
    {
        if (edit.ReservedFreeBytes is < 0)
            return new(StorageAreaOutcome.InvalidRequest, Field: "reservedFreeBytes", Code: "invalid_value");
        if (edit.ClearReservedFreeBytes && edit.ReservedFreeBytes is not null)
            return new(StorageAreaOutcome.InvalidRequest, Field: "reservedFreeBytes", Code: "invalid_value");
        if (edit.MountCheckSpecified && edit.MountCheckRequired == true && string.IsNullOrWhiteSpace(edit.MountSource))
            return new(StorageAreaOutcome.InvalidRequest, Field: "mountSource", Code: "required");
        if (edit.MountCheckSpecified && edit.MountCheckRequired != true && !string.IsNullOrWhiteSpace(edit.MountSource))
            return new(StorageAreaOutcome.InvalidRequest, Field: "mountSource", Code: "unexpected");

        string? display = null;
        string? normalized = null;
        if (edit.Name is not null)
        {
            try
            {
                (display, normalized) = StorageArea.Names(edit.Name);
            }
            catch (ArgumentException)
            {
                return new(StorageAreaOutcome.InvalidRequest, Field: "name", Code: "invalid_value");
            }
        }

        StorageAreaRootInspection? inspected = null;
        if (edit.RootDirectory is not null)
        {
            if (string.IsNullOrWhiteSpace(edit.RootDirectory) || edit.RootDirectory.Contains('\0') || !Path.IsPathFullyQualified(edit.RootDirectory))
                return new(StorageAreaOutcome.InvalidPath, Field: "rootDirectory");
            if (!policy.IsAllowed(edit.RootDirectory, policy.LoadMounts()))
                return new(StorageAreaOutcome.PathNotAllowed, Field: "rootDirectory", Code: "path_not_allowed");
            inspected = StorageAreaRoot.Inspect(edit.RootDirectory);
            if (inspected.Failure is { } failure)
                return new(failure, Field: "rootDirectory");
        }

        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({StorageAreaWriteLockKey})", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({StorageLocks.WorkspaceBinding})", cancellationToken);
        var area = await context.StorageAreas.SingleOrDefaultAsync(item => item.Id == areaId, cancellationToken);
        if (area is null) return new(StorageAreaOutcome.AreaNotFound);

        var root = inspected?.Canonical ?? area.RootDirectory;
        var rootChanged = !string.Equals(root, area.RootDirectory, StringComparison.Ordinal);
        var required = edit.MountCheckSpecified ? edit.MountCheckRequired == true : area.MountCheckRequired;
        var source = edit.MountCheckSpecified ? (required ? edit.MountSource : null) : area.MountSource;
        if (required && (rootChanged || edit.MountCheckSpecified))
        {
            var mount = PhysicalVolumeIdentity.FindMountAt(root, StorageAreaMountInfo.PathFor(configuration));
            if (mount is null || !PhysicalVolumeIdentity.IsMountPoint(mount, root)
                || !string.Equals(mount.Source, source, StringComparison.Ordinal))
                return new(StorageAreaOutcome.MountMismatch, Field: "mountSource", Code: "mount_mismatch");
        }

        if (rootChanged && await HasActiveMoveAsync(context, areaId, cancellationToken))
            return new(StorageAreaOutcome.AreaHasPendingMove, Field: "rootDirectory", Code: "area_has_pending_move");
        if (rootChanged
            && await context.WorkspaceStorageBindings.AnyAsync(binding => binding.StorageAreaId == areaId, cancellationToken))
            return new(StorageAreaOutcome.AreaHasWorkspaces, Field: "rootDirectory", Code: "area_has_workspaces");

        if (rootChanged || normalized is not null)
        {
            var existing = await context.StorageAreas.AsNoTracking()
                .Where(item => item.Id != areaId)
                .Select(item => new { item.NormalizedName, item.RootDirectory })
                .ToListAsync(cancellationToken);
            if (rootChanged && existing.Any(item => item.RootDirectory == root))
                return new(StorageAreaOutcome.RootTaken, Field: "rootDirectory", Code: "root_taken");
            if (normalized is not null && existing.Any(item => item.NormalizedName == normalized))
                return new(StorageAreaOutcome.NameTaken, Field: "name", Code: "name_taken");
            if (rootChanged && existing.Any(item => StorageRootPath.Overlaps(item.RootDirectory, root)))
                return new(StorageAreaOutcome.PathOverlaps, Field: "rootDirectory", Code: "path_overlaps");
        }

        var now = time.GetUtcNow();
        if (normalized is not null) area.Rename(display);
        if (edit.ClearReservedFreeBytes) area.Reserve(null);
        else if (edit.ReservedFreeBytes is { } reserved) area.Reserve(reserved);
        if (rootChanged) area.Retarget(root, PhysicalVolumeIdentity.For(root));
        if (edit.Enabled is { } enabled) area.SetEnabled(enabled);
        if (edit.MountCheckSpecified) area.SetMountCheck(required, source);
        area.MarkUpdated(now);

        var action = edit.Enabled switch
        {
            false => AuditActions.StorageAreaDisabled,
            true => AuditActions.StorageAreaEnabled,
            _ => AuditActions.StorageAreaUpdated
        };
        context.RecordAudit(AuditEvent.Record(
            now, actor, AuditActorKind.PlatformAdmin, action, null,
            "storage_area", area.Id.ToString("D"), Details(area)));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return UniqueFailure((PostgresException)exception.InnerException);
        }
        await transaction.CommitAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
        return new(StorageAreaOutcome.Updated, area.ToEntry());
    }

    public async Task<StorageAreaCreation> DeleteAsync(Guid areaId, UserId actor, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({StorageAreaWriteLockKey})", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({StorageLocks.WorkspaceBinding})", cancellationToken);
        var area = await context.StorageAreas.SingleOrDefaultAsync(item => item.Id == areaId, cancellationToken);
        if (area is null) return new(StorageAreaOutcome.AreaNotFound);
        if (await HasActiveMoveAsync(context, areaId, cancellationToken))
            return new(StorageAreaOutcome.AreaHasPendingMove, Field: "areaId", Code: "area_has_pending_move");
        if (await context.WorkspaceStorageBindings.AnyAsync(binding => binding.StorageAreaId == areaId, cancellationToken))
            return new(StorageAreaOutcome.AreaHasWorkspaces, Field: "areaId", Code: "area_has_workspaces");

        var now = time.GetUtcNow();
        context.StorageAreas.Remove(area);
        context.RecordAudit(AuditEvent.Record(
            now, actor, AuditActorKind.PlatformAdmin, AuditActions.StorageAreaDeleted, null,
            "storage_area", area.Id.ToString("D"), Details(area)));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.RestrictViolation })
        {
            return new(StorageAreaOutcome.AreaHasWorkspaces, Field: "areaId", Code: "area_has_workspaces");
        }
        await transaction.CommitAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
        return new(StorageAreaOutcome.Deleted, area.ToEntry());
    }

    private static Task<bool> HasActiveMoveAsync(PlatformDbContext context, Guid areaId, CancellationToken cancellationToken) =>
        context.WorkspaceMoves.AnyAsync(move => (move.SourceAreaId == areaId || move.TargetAreaId == areaId)
            && move.State != WorkspaceMoveState.Completed && move.State != WorkspaceMoveState.Failed, cancellationToken);

    public async Task<StorageAreaEntry?> FindAsync(Guid areaId, CancellationToken cancellationToken)
    {
        await catalog.EnsureLoadedAsync(cancellationToken);
        return catalog.Areas.SingleOrDefault(area => area.Id == areaId);
    }

    public async Task<IReadOnlyList<StorageAreaWorkspaceView>?> WorkspacesAsync(Guid areaId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        if (!await context.StorageAreas.AnyAsync(area => area.Id == areaId, cancellationToken)) return null;
        return await (
                from binding in context.WorkspaceStorageBindings.AsNoTracking()
                join tenant in context.Tenants.AsNoTracking() on binding.TenantId equals tenant.Id
                where binding.StorageAreaId == areaId
                orderby tenant.Name
                select new StorageAreaWorkspaceView(tenant.Id.Value, tenant.Name))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<StorageAreaView>> ListAsync(CancellationToken cancellationToken)
    {
        await catalog.EnsureLoadedAsync(cancellationToken);
        var areas = catalog.Areas;
        if (areas.Count == 0) return [];
        var measurements = await MeasureAsync(areas, cancellationToken);
        return areas.Select(area => ToView(area, measurements[CentralStorageAreas.CapacityKey(area)], catalog.WorkspaceCount(area.Id))).ToList();
    }

    public async Task<StorageAreaView> ViewAsync(StorageAreaEntry area, CancellationToken cancellationToken)
    {
        await catalog.EnsureLoadedAsync(cancellationToken);
        var areas = catalog.Areas.Any(item => item.Id == area.Id) ? catalog.Areas : [.. catalog.Areas, area];
        var measurements = await MeasureAsync(areas, cancellationToken);
        return ToView(area, measurements[CentralStorageAreas.CapacityKey(area)], catalog.WorkspaceCount(area.Id));
    }

    private static StorageAreaCreation UniqueFailure(PostgresException exception)
    {
        if (exception.ConstraintName == "ux_storage_areas_root")
            return new(StorageAreaOutcome.RootTaken, Field: "rootDirectory", Code: "root_taken");
        if (exception.ConstraintName == "ux_storage_areas_name")
            return new(StorageAreaOutcome.NameTaken, Field: "name", Code: "name_taken");
        throw exception;
    }

    private static Dictionary<string, object?> Details(StorageArea area) => new()
    {
        ["name"] = area.Name,
        ["rootDirectory"] = area.RootDirectory,
        ["reservedFreeBytes"] = area.ReservedFreeBytes,
        ["enabled"] = area.Enabled,
        ["mountCheckRequired"] = area.MountCheckRequired
    };

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await catalog.RefreshAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Storage area catalog refresh after write failed ({ExceptionType}).", exception.GetType().Name);
        }
    }

    private async Task<Dictionary<string, StorageReadinessProbe.AreaMeasurement>> MeasureAsync(IReadOnlyList<StorageAreaEntry> areas, CancellationToken cancellationToken)
    {
        var measurements = await Task.WhenAll(areas.Select(area => readiness.MeasureAsync(CentralStorageAreas.CapacityRoot(area), cancellationToken)));
        return areas.Select((area, index) => (Key: CentralStorageAreas.CapacityKey(area), Measurement: measurements[index]))
            .ToDictionary(item => item.Key, item => item.Measurement, StringComparer.Ordinal);
    }

    private static StorageAreaView ToView(StorageAreaEntry area, StorageReadinessProbe.AreaMeasurement measurement, int workspaceCount)
    {
        var measured = measurement.Capacity;
        var view = measurement.TimedOut
            ? new StorageAreaCapacityView(null, null, null, 0, StorageCapacityStatus.CapacityUnavailable, false, StorageAreaUnavailableReason.ProbeTimeout)
            : measured is null
                ? new StorageAreaCapacityView(null, null, null, 0, StorageCapacityStatus.CapacityUnavailable, false, StorageAreaUnavailableReason.Unreadable)
                : new StorageAreaCapacityView(measured.TotalBytes, measured.UsedBytes, measured.FreeBytes, measured.AllocatableBytes, measured.Status, measured.Available,
                    measured.UnavailableReason, measured.Diagnostic);
        return new StorageAreaView(area.Id, area.Name, area.RootDirectory, area.VolumeIdentity, measured?.ReservedFreeBytes ?? area.ReservedFreeBytes,
            area.Enabled, area.MountCheckRequired, area.MountSource, area.CreatedAt, area.UpdatedAt,
            workspaceCount, workspaceCount > 0, view, measurement.LastAnsweredAt);
    }
}

