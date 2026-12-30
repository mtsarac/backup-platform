using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class ReplicaRepairLookup(Func<TenantId?, PlatformDbContext> open)
{
    public async Task<bool> CanCleanupTargetAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string targetKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null || !operation.HasLease(leaseToken, now)) return false;
        if (operation.TargetKey != targetKey && !TemporaryObjectName.IsSibling(operation.TargetKey, targetKey)) return false;

        var hasVerified = await context.BackupReplicas
            .AnyAsync(r => r.TenantId == tenantId && r.ArtifactId == operation.ArtifactId &&
                r.StorageProvider == operation.StorageProvider &&
                r.StorageConnectionId == operation.StorageConnectionId &&
                r.VerificationState == "Verified" &&
                r.Status != BackupReplicaStatus.Deleted, cancellationToken);
        if (hasVerified) return false;

        return true;
    }

    public async Task<ReplicaRepairOperation?> FindOperationAsync(TenantId tenantId, Guid operationId, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        return await context.ReplicaRepairOperations.AsNoTracking()
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);
    }

    public async Task<IReadOnlyList<ReplicaRepairRefusalView>> ListRefusalsAsync(TenantId tenantId, IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var rows = await context.ReplicaRepairRefusals.AsNoTracking()
            .Where(r => r.TenantId == tenantId && artifactIds.Contains(r.ArtifactId)).ToListAsync(cancellationToken);
        return [.. rows.Select(r => new ReplicaRepairRefusalView(r.ArtifactId, r.StorageConnectionId, r.StorageProvider, r.Code, r.RefusedAt))];
    }

    public async Task<BackupArtifact?> FindArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        return await context.BackupArtifacts.AsNoTracking().Include(a => a.Replicas)
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == artifactId, cancellationToken);
    }

    public async Task<BackupDestination?> FindRunDestinationAsync(TenantId tenantId, Guid artifactId, Guid storageConnectionId, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var artifact = await context.BackupArtifacts.AsNoTracking().SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == artifactId, cancellationToken);
        var attempt = artifact is null ? null : await context.BackupRunAttempts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == artifact.AttemptId, cancellationToken);
        var run = attempt is null ? null : await context.BackupRuns.AsNoTracking().SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == attempt.RunId, cancellationToken);
        return run?.Configuration.Destinations.FirstOrDefault(d => d.StorageConnectionId == storageConnectionId);
    }

    public async Task<ReplicaRepairOperationView?> GetOperationAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var op = await context.ReplicaRepairOperations
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.ArtifactId == artifactId && r.Id == operationId, cancellationToken);

        return op is null ? null : ToView(op);
    }

    public async Task<IReadOnlyList<ReplicaRepairOperationView>> ListOperationsAsync(
        TenantId tenantId,
        Guid artifactId,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var list = await context.ReplicaRepairOperations
            .AsNoTracking()
            .Where(r => r.TenantId == tenantId && r.ArtifactId == artifactId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(25)
            .ToListAsync(cancellationToken);

        return list.Select(ToView).ToList();
    }

    private static ReplicaRepairOperationView ToView(ReplicaRepairOperation r) =>
        new(
            r.Id,
            r.ArtifactId,
            r.StorageConnectionId,
            r.StorageProvider,
            r.SourceReplicaId,
            r.TargetReplicaId,
            r.TargetKey,
            r.Status.ToString(),
            r.FailureCode,
            r.FailureReason,
            r.TransferredBytes,
            r.TotalBytes,
            r.CreatedAt,
            r.StartedAt,
            r.CompletedAt,
            r.CancellationRequestedAt,
            r.RequestedByUserId,
            r.AttemptCount,
            r.MaxAttempts,
            r.NextRetryAt,
            r.LastAttemptAt,
            r.LastFailureCode,
            r.IsExhausted);
}
