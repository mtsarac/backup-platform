using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Storage;

public enum StorageAreaAssignmentOutcome
{
    Assigned,
    AreaNotFound,
    AreaDisabled,
    WorkspaceNotFound
}

public sealed record StorageAreaAssignmentResult(StorageAreaAssignmentOutcome Outcome, int AssignedWorkspaces = 0);

public sealed class StorageAreaAssignmentService(
    DbContextOptions<PlatformDbContext> options,
    StorageAreaCatalog catalog,
    TimeProvider time,
    ILogger<StorageAreaAssignmentService> logger)
{
    private const long WorkspaceBindingLockKey = StorageLocks.WorkspaceBinding;

    public async Task<StorageAreaAssignmentResult> AssignUnboundAsync(Guid areaId, UserId actor, CancellationToken cancellationToken)
    {
        if (areaId == Guid.Empty) return new(StorageAreaAssignmentOutcome.AreaNotFound);
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({WorkspaceBindingLockKey})", cancellationToken);
        var area = await context.StorageAreas.SingleOrDefaultAsync(item => item.Id == areaId, cancellationToken);
        if (area is null) return new(StorageAreaAssignmentOutcome.AreaNotFound);
        if (!area.Enabled) return new(StorageAreaAssignmentOutcome.AreaDisabled);

        var bound = context.WorkspaceStorageBindings.Select(binding => binding.TenantId);
        var unbound = await context.Tenants.Where(tenant => !bound.Contains(tenant.Id)).Select(tenant => tenant.Id).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        foreach (var workspace in unbound)
        {
            context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(workspace, areaId, now));
            context.RecordAudit(Assigned(now, actor, areaId, workspace));
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
        return new(StorageAreaAssignmentOutcome.Assigned, unbound.Count);
    }

    public async Task<StorageAreaAssignmentResult> AssignAsync(Guid areaId, TenantId workspaceId, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        if (areaId == Guid.Empty) return new(StorageAreaAssignmentOutcome.AreaNotFound);
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({WorkspaceBindingLockKey})", cancellationToken);
        var area = await context.StorageAreas.SingleOrDefaultAsync(item => item.Id == areaId, cancellationToken);
        if (area is null) return new(StorageAreaAssignmentOutcome.AreaNotFound);
        if (!area.Enabled) return new(StorageAreaAssignmentOutcome.AreaDisabled);
        if (!await context.Tenants.AnyAsync(tenant => tenant.Id == workspaceId, cancellationToken))
            return new(StorageAreaAssignmentOutcome.WorkspaceNotFound);

        var now = time.GetUtcNow();
        var binding = await context.WorkspaceStorageBindings.SingleOrDefaultAsync(item => item.TenantId == workspaceId, cancellationToken);
        if (binding is null) context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(workspaceId, areaId, now));
        else binding.Assign(areaId, now);
        context.RecordAudit(Assigned(now, actor, areaId, workspaceId));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await RefreshAsync(cancellationToken);
        return new(StorageAreaAssignmentOutcome.Assigned, 1);
    }

    private static AuditEvent Assigned(DateTimeOffset now, UserId actor, Guid areaId, TenantId workspaceId) =>
        AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, AuditActions.StorageAreaWorkspaceAssigned, null,
            "storage_area", areaId.ToString("D"), new Dictionary<string, object?> { ["workspaceId"] = workspaceId.ToString() });

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await catalog.RefreshAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Storage area catalog refresh after assignment failed ({ExceptionType}).", exception.GetType().Name);
        }
    }
}
