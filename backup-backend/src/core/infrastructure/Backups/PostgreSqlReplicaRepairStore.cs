using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlReplicaRepairStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant) : IReplicaRepairStore
{
    private readonly ReplicaRepairLookup lookup = new(tenantId => tenantId is null
        ? PlatformOperationsDbContext.Create(options)
        : PlatformDbContext.ForTenant(options, tenant, tenantId));
    private readonly ReplicaRepairPersistence persistence = new(tenantId => tenantId is null
        ? PlatformOperationsDbContext.Create(options)
        : PlatformDbContext.ForTenant(options, tenant, tenantId));
    private readonly ReplicaRepairVerification verification = new(tenantId => tenantId is null
        ? PlatformOperationsDbContext.Create(options)
        : PlatformDbContext.ForTenant(options, tenant, tenantId));

    public Task<ReplicaRepairOperationView?> GetOperationAsync(TenantId tenantId, Guid artifactId, Guid operationId, CancellationToken cancellationToken) =>
        lookup.GetOperationAsync(tenantId, artifactId, operationId, cancellationToken);

    public Task<ReplicaRepairAdmissionResult> AdmitRepairAsync(TenantId tenantId, Guid artifactId, Guid? storageConnectionId, string? storageProvider, DateTimeOffset now, CancellationToken cancellationToken, Guid? excludeOperationId = null) =>
        verification.AdmitRepairAsync(tenantId, artifactId, storageConnectionId, storageProvider, now, cancellationToken, excludeOperationId);

    public Task<bool> PinSourceAsync(TenantId tenantId, Guid operationId, Guid leaseToken, Guid sourceReplicaId, string targetKey, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.PinSourceAsync(tenantId, operationId, leaseToken, sourceReplicaId, targetKey, now, cancellationToken);

    public Task<bool> CanCleanupTargetAsync(TenantId tenantId, Guid operationId, Guid leaseToken, string targetKey, DateTimeOffset now, CancellationToken cancellationToken) =>
        lookup.CanCleanupTargetAsync(tenantId, operationId, leaseToken, targetKey, now, cancellationToken);

    public Task<ReplicaRepairLeaseRenewal> RenewLeaseAsync(TenantId tenantId, Guid operationId, Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
        persistence.RenewLeaseAsync(tenantId, operationId, leaseToken, now, leaseDuration, cancellationToken);

    public Task<bool> UpdateProgressAsync(TenantId tenantId, Guid operationId, Guid leaseToken, long transferredBytes, long totalBytes, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.UpdateProgressAsync(tenantId, operationId, leaseToken, transferredBytes, totalBytes, now, cancellationToken);

    public Task<BackupReplica> CompleteOperationAsync(TenantId tenantId, Guid operationId, Guid leaseToken, BackupReplica newReplica, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.CompleteOperationAsync(tenantId, operationId, leaseToken, newReplica, now, cancellationToken);

    public Task<bool> FailOperationAsync(TenantId tenantId, Guid operationId, Guid leaseToken, string failureCode, string? reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.FailOperationAsync(tenantId, operationId, leaseToken, failureCode, reason, now, cancellationToken);

    public Task<bool> FailTargetConflictAsync(TenantId tenantId, Guid operationId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.FailTargetConflictAsync(tenantId, operationId, leaseToken, now, cancellationToken);

    public Task<bool> ScheduleRetryAsync(TenantId tenantId, Guid operationId, Guid leaseToken, string failureCode, string? reason, DateTimeOffset nextRetryAt, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.ScheduleRetryAsync(tenantId, operationId, leaseToken, failureCode, reason, nextRetryAt, now, cancellationToken);

    public Task RecordRepairOrphanAsync(TenantId tenantId, Guid artifactId, Guid storageConnectionId, string storageProvider, string storageTarget, string key, long sizeBytes, string checksum, DateTimeOffset now, CancellationToken cancellationToken, bool quarantine = false) =>
        verification.RecordRepairOrphanAsync(tenantId, artifactId, storageConnectionId, storageProvider, storageTarget, key, sizeBytes, checksum, now, cancellationToken, quarantine);

    public Task<BackupArtifact?> FindArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        lookup.FindArtifactAsync(tenantId, artifactId, cancellationToken);

    public Task RecordRefusalAsync(TenantId tenantId, Guid artifactId, Guid? storageConnectionId, Guid? operationId, string code, Guid? requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.RecordRefusalAsync(tenantId, artifactId, storageConnectionId, operationId, code, requestedByUserId, now, cancellationToken);

    public Task<bool> CancelOperationAsync(TenantId tenantId, Guid operationId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.CancelOperationAsync(tenantId, operationId, leaseToken, now, cancellationToken);

    public Task<ReplicaRepairAdmissionResult> CreateOperationAsync(ReplicaRepairOperation operation, CancellationToken cancellationToken) =>
        persistence.CreateOperationAsync(operation, () => verification.RecheckAsync(operation, cancellationToken), cancellationToken);

    public Task<bool> RequestCancellationAsync(TenantId tenantId, Guid artifactId, Guid operationId, DateTimeOffset now, CancellationToken cancellationToken) =>
        persistence.RequestCancellationAsync(tenantId, artifactId, operationId, now, cancellationToken);

    public Task<IReadOnlyList<ReplicaRepairOperationView>> ListOperationsAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        lookup.ListOperationsAsync(tenantId, artifactId, cancellationToken);

    public Task<IReadOnlyList<ReplicaRepairRefusalView>> ListRefusalsAsync(TenantId tenantId, IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken) =>
        lookup.ListRefusalsAsync(tenantId, artifactIds, cancellationToken);
}
