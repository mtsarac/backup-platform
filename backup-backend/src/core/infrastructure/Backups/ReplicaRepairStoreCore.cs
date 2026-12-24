using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class ReplicaRepairStoreCore(Func<TenantId?, PlatformDbContext> open)
{
    private readonly ReplicaRepairLookup lookup = new(open);
    private readonly ReplicaRepairPersistence persistence = new(open);
    private readonly ReplicaRepairVerification verification = new(open);

    public Task<ReplicaRepairAdmissionResult> AdmitRepairAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid? storageConnectionId,
        string? storageProvider,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        Guid? excludeOperationId = null) =>
        verification.AdmitRepairAsync(tenantId, artifactId, storageConnectionId, storageProvider, now, cancellationToken, excludeOperationId);

    public Task RecordRefusalAsync(TenantId tenantId, Guid artifactId, Guid? storageConnectionId, Guid? operationId,
        string code, Guid? requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.RecordRefusalAsync(tenantId, artifactId, storageConnectionId, operationId, code, requestedByUserId, now, cancellationToken);

    public async Task RecordAutomaticRefusalAsync(TenantId tenantId, Guid artifactId, Guid storageConnectionId, string storageProvider,
        string code, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_artifacts
            WHERE "TenantId" = {tenantId.Value} AND "Id" = {artifactId} FOR NO KEY UPDATE
            """).ToListAsync(cancellationToken);
        await ReplicaRepairPersistence.UpsertAutomaticRefusalAsync(context, tenantId, artifactId, storageConnectionId, storageProvider, code, now, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReplicaRepairRefusalView>> ListRefusalsAsync(TenantId tenantId, IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var rows = await context.ReplicaRepairRefusals.AsNoTracking()
            .Where(r => artifactIds.Contains(r.ArtifactId)).ToListAsync(cancellationToken);
        return [.. rows.Select(r => new ReplicaRepairRefusalView(r.ArtifactId, r.StorageConnectionId, r.StorageProvider, r.Code, r.RefusedAt))];
    }

    public Task<ReplicaRepairAdmissionResult> CreateOperationAsync(
        ReplicaRepairOperation operation,
        CancellationToken cancellationToken) =>
        persistence.CreateOperationAsync(operation, () => verification.RecheckAsync(operation, cancellationToken), cancellationToken);

    public Task<bool> PinSourceAsync(TenantId tenantId, Guid operationId, Guid leaseToken, Guid sourceReplicaId, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.PinSourceAsync(tenantId, operationId, leaseToken, sourceReplicaId, now, cancellationToken);

    public Task<bool> PinSourceAsync(TenantId tenantId, Guid operationId, Guid leaseToken, Guid sourceReplicaId, string targetKey, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.PinSourceAsync(tenantId, operationId, leaseToken, sourceReplicaId, targetKey, now, cancellationToken);

    public Task<bool> CanCleanupTargetAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string targetKey,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        lookup.CanCleanupTargetAsync(tenantId, operationId, leaseToken, targetKey, now, cancellationToken);

    public async Task<ReplicaRepairOperation?> ClaimOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ReplicaRepairPersistence.ClaimLockKey})", cancellationToken);
        var operation = await context.ReplicaRepairOperations.FromSqlInterpolated($"""
            SELECT *, xmin FROM replica_repair_operations
            WHERE "TenantId" = {tenantId.Value} AND "Id" = {operationId}
            FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);

        if (operation is null || operation.Status != ReplicaRepairStatus.Pending) return null;
        if (operation.CancellationRequestedAt != null)
        {
            operation.CancelPending(now);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        if (operation.NextRetryAt > now) return null;

        PlatformDbContext? capacity = context.IsPlatformOperations ? null : open(null);
        try
        {
            var active = (capacity ?? context).ReplicaRepairOperations.Where(r => r.Status == ReplicaRepairStatus.InProgress);
            if (await active.CountAsync(cancellationToken) >= ReplicaRepairLimits.MaxGlobalConcurrentRepairs ||
                await active.CountAsync(r => r.TenantId == tenantId, cancellationToken) >= ReplicaRepairLimits.MaxTenantConcurrentRepairs)
                return null;
        }
        finally
        {
            if (capacity is not null) await capacity.DisposeAsync();
        }

        operation.Claim(leaseToken, leaseOwner, now, leaseDuration);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return operation;
    }

    public Task<ReplicaRepairLeaseRenewal> RenewLeaseAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken) =>
        persistence.RenewLeaseAsync(tenantId, operationId, leaseToken, now, leaseDuration, cancellationToken);

    public Task<bool> UpdateProgressAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        long transferredBytes,
        long totalBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        persistence.UpdateProgressAsync(tenantId, operationId, leaseToken, transferredBytes, totalBytes, now, cancellationToken);

    public Task<BackupReplica> CompleteOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        BackupReplica newReplica,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        persistence.CompleteOperationAsync(tenantId, operationId, leaseToken, newReplica, now, cancellationToken);

    public Task<bool> FailOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string failureCode,
        string? reason,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        persistence.FailOperationAsync(tenantId, operationId, leaseToken, failureCode, reason, now, cancellationToken);

    public Task<bool> ScheduleRetryAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string failureCode,
        string? reason,
        DateTimeOffset nextRetryAt,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        persistence.ScheduleRetryAsync(tenantId, operationId, leaseToken, failureCode, reason, nextRetryAt, now, cancellationToken);

    public Task<bool> FailTargetConflictAsync(
        TenantId tenantId, Guid operationId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.FailTargetConflictAsync(tenantId, operationId, leaseToken, now, cancellationToken);

    public Task RecordRepairOrphanAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid storageConnectionId,
        string storageProvider,
        string storageTarget,
        string key,
        long sizeBytes,
        string checksum,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        bool quarantine = false) =>
        verification.RecordRepairOrphanAsync(tenantId, artifactId, storageConnectionId, storageProvider, storageTarget, key, sizeBytes, checksum, now, cancellationToken, quarantine);

    public Task<ReplicaRepairOperation?> ClaimDueRepairAsync(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken,
        TenantId? tenantId = null,
        bool backendExecutedOnly = false) =>
        persistence.ClaimDueRepairAsync(leaseOwner, now, leaseDuration, cancellationToken, tenantId, backendExecutedOnly);

    public Task<ReplicaRepairOperation?> ClaimAgentRepairAsync(
        AgentIdentity identity,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken) =>
        persistence.ClaimAgentRepairAsync(identity, now, leaseDuration, cancellationToken);

    public Task<ReplicaRepairOperation?> FindOperationAsync(TenantId tenantId, Guid operationId, CancellationToken cancellationToken) =>
        lookup.FindOperationAsync(tenantId, operationId, cancellationToken);

    public Task<BackupArtifact?> FindArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        lookup.FindArtifactAsync(tenantId, artifactId, cancellationToken);

    public Task<BackupDestination?> FindRunDestinationAsync(TenantId tenantId, Guid artifactId, Guid storageConnectionId, CancellationToken cancellationToken) =>
        lookup.FindRunDestinationAsync(tenantId, artifactId, storageConnectionId, cancellationToken);

    public Task<int> RecoverStaleRepairsAsync(
        DateTimeOffset now,
        TimeSpan initialRetryDelay,
        CancellationToken cancellationToken) =>
        verification.RecoverStaleRepairsAsync(now, initialRetryDelay, cancellationToken);

    public Task<IReadOnlyList<ReplicaRepairOperation>> DiscoverEligibleRepairsAsync(
        DateTimeOffset now,
        int maxBatch,
        CancellationToken cancellationToken,
        TenantId? tenantId = null) =>
        verification.DiscoverEligibleRepairsAsync(now, maxBatch, cancellationToken, tenantId);

    public Task<bool> RequestCancellationAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        persistence.RequestCancellationAsync(tenantId, artifactId, operationId, now, cancellationToken);

    public Task<bool> CancelOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        persistence.CancelOperationAsync(tenantId, operationId, leaseToken, now, cancellationToken);

    public Task<ReplicaRepairOperationView?> GetOperationAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid operationId,
        CancellationToken cancellationToken) =>
        lookup.GetOperationAsync(tenantId, artifactId, operationId, cancellationToken);

    public Task<IReadOnlyList<ReplicaRepairOperationView>> ListOperationsAsync(
        TenantId tenantId,
        Guid artifactId,
        CancellationToken cancellationToken) =>
        lookup.ListOperationsAsync(tenantId, artifactId, cancellationToken);
}
