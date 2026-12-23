using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class ReplicaRepairPersistence(Func<TenantId?, PlatformDbContext> open)
{
    internal const long ClaimLockKey = 0x4250_5252_434C_4D01;

    public async Task<ReplicaRepairAdmissionResult> CreateOperationAsync(
        ReplicaRepairOperation operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await using var context = open(null);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_artifacts
            WHERE "TenantId" = {operation.TenantId.Value} AND "Id" = {operation.ArtifactId} FOR NO KEY UPDATE
            """).ToListAsync(cancellationToken);
        if (!operation.IsTerminal)
        {
            var decision = await ReserveQuotaAsync(context, operation, operation.CreatedAt, cancellationToken);
            if (!decision.Allowed)
                return Denied(decision);
        }

        context.ReplicaRepairOperations.Add(operation);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception))
        {
            return new(false, "repair_already_in_progress", "A repair is already in progress for this destination.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new(true, null, null);
    }

    internal static async Task<BackupAdmissionDecision> ReserveQuotaAsync(
        PlatformDbContext context, ReplicaRepairOperation operation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!await TenantUsageEngine.LockTenantAsync(context, operation.TenantId, cancellationToken))
            return BackupAdmissionDecision.Denied(BackupAdmissionDenialCodes.SubscriptionRequired);

        var artifact = await context.BackupArtifacts.AsNoTracking().Include(a => a.Replicas)
            .SingleAsync(a => a.TenantId == operation.TenantId && a.Id == operation.ArtifactId, cancellationToken);
        var connection = operation.StorageConnectionId == Guid.Empty
            ? null
            : await context.StorageConnections.AsNoTracking()
                .SingleOrDefaultAsync(c => c.TenantId == operation.TenantId && c.Id == operation.StorageConnectionId, cancellationToken);
        return await PostgreSqlBackupAdmissionPolicy.AdmitReplicaRepairAsync(
            context, operation.TenantId, artifact, operation.StorageProvider, operation.StorageConnectionId, connection, now, cancellationToken, reserveOn: operation);
    }

    internal static ReplicaRepairAdmissionResult Denied(BackupAdmissionDecision decision) =>
        new(false, decision.DenialCode, $"Replica repair was not admitted: {decision.DenialCode}.");

    public async Task RecordRefusalAsync(TenantId tenantId, Guid artifactId, Guid? storageConnectionId, Guid? operationId,
        string code, Guid? requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var actor = requestedByUserId is { } userId ? new UserId(userId) : UserId.System;
        context.RecordAudit(AuditEvent.Record(now, actor, BackupAudit.ActorKind(actor), AuditActions.ReplicaRepairRefused, tenantId,
            "backup_artifact", artifactId.ToString("D"),
            new Dictionary<string, object?>
            {
                ["artifactId"] = artifactId.ToString("D"),
                ["storageConnectionId"] = storageConnectionId?.ToString("D"),
                ["repairId"] = operationId?.ToString("D"),
                ["code"] = code,
                ["result"] = "refused"
            }));
        await context.SaveChangesAsync(cancellationToken);
    }

    public Task<bool> PinSourceAsync(TenantId tenantId, Guid operationId, Guid leaseToken, Guid sourceReplicaId, DateTimeOffset now, CancellationToken cancellationToken) =>
        PinSourceAsync(tenantId, operationId, leaseToken, sourceReplicaId, "default.bak", now, cancellationToken);

    public async Task<bool> PinSourceAsync(TenantId tenantId, Guid operationId, Guid leaseToken, Guid sourceReplicaId, string targetKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var operations = await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM replica_repair_operations WHERE "TenantId" = {tenantId.Value} AND "Id" = {operationId} FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (operations.Count == 0) return false;
        var operation = await context.ReplicaRepairOperations.SingleAsync(entity => entity.TenantId == tenantId && entity.Id == operationId, cancellationToken);
        if (!operation.HasLease(leaseToken, now) || operation.CancellationRequestedAt is not null) return false;
        var sources = await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_replicas
            WHERE "TenantId" = {tenantId.Value} AND "ArtifactId" = {operation.ArtifactId} AND "Id" = {sourceReplicaId} FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (sources.Count == 0) return false;
        var source = await context.BackupReplicas.AsNoTracking().SingleAsync(entity => entity.TenantId == tenantId && entity.Id == sourceReplicaId, cancellationToken);
        if (!ReplicaRepairSourceEvaluator.IsEligibleSource(source, now)) return false;
        operation.SetTargetIntent(source.Id, targetKey);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<ReplicaRepairLeaseRenewal> RenewLeaseAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null || !operation.HasLease(leaseToken, now)) return ReplicaRepairLeaseRenewal.Lost;

        var cancellationRequested = operation.CancellationRequestedAt != null;
        operation.RenewLease(leaseToken, now, leaseDuration);
        await context.SaveChangesAsync(cancellationToken);
        return ReplicaRepairLeaseRenewal.Active(cancellationRequested);
    }

    public async Task<bool> UpdateProgressAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        long transferredBytes,
        long totalBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null || !operation.HasLease(leaseToken, now)) return false;

        operation.UpdateProgress(leaseToken, transferredBytes, totalBytes, now);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<BackupReplica> CompleteOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        BackupReplica newReplica,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null || !operation.HasLease(leaseToken, now))
            throw new InvalidOperationException("Repair operation lease is lost, expired, or invalid.");

        var artifact = await context.BackupArtifacts
            .Include(a => a.Replicas)
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == operation.ArtifactId, cancellationToken);

        if (artifact is null)
            throw new InvalidOperationException("Artifact not found during completion.");

        var existingVerified = artifact.Replicas.FirstOrDefault(r =>
            r.VerificationState == "Verified" &&
            r.Status != BackupReplicaStatus.Deleted &&
            r.StorageProvider == newReplica.StorageProvider &&
            r.StorageConnectionId == newReplica.StorageConnectionId);

        if (existingVerified is not null)
        {
            operation.Succeed(leaseToken, existingVerified.Id, now);
            await context.SaveChangesAsync(cancellationToken);
            return existingVerified;
        }

        artifact.AddRepairedReplica(newReplica);

        if (!context.BackupReplicas.Local.Contains(newReplica) && !await context.BackupReplicas.AnyAsync(r => r.Id == newReplica.Id, cancellationToken))
        {
            context.BackupReplicas.Add(newReplica);
        }
        operation.Succeed(leaseToken, newReplica.Id, now);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await context.Entry(operation).ReloadAsync(cancellationToken);
            if (!operation.HasLease(leaseToken, now))
                throw new InvalidOperationException("Repair operation lease is lost, expired, or invalid after reload.");
            operation.Succeed(leaseToken, newReplica.Id, now);
            await context.SaveChangesAsync(cancellationToken);
        }
        return newReplica;
    }

    public async Task<bool> FailOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string failureCode,
        string? reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null) return false;

        if (operation.HasLease(leaseToken, now))
        {
            operation.Fail(leaseToken, failureCode, reason, now);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        if (operation.Status == ReplicaRepairStatus.InProgress && operation.LeaseExpiresAt <= now && operation.LeaseToken == leaseToken)
        {
            operation.MarkStaleFailed(failureCode, reason, now);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }

    public async Task<bool> ScheduleRetryAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        string failureCode,
        string? reason,
        DateTimeOffset nextRetryAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null) return false;

        if (operation.HasLease(leaseToken, now))
        {
            operation.ScheduleRetry(leaseToken, failureCode, reason, nextRetryAt, now);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }

    public async Task<bool> FailTargetConflictAsync(
        TenantId tenantId, Guid operationId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var artifactId = await context.ReplicaRepairOperations.AsNoTracking()
            .Where(r => r.TenantId == tenantId && r.Id == operationId)
            .Select(r => r.ArtifactId).SingleOrDefaultAsync(cancellationToken);
        if (artifactId == Guid.Empty) return false;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_artifacts
            WHERE "TenantId" = {tenantId.Value} AND "Id" = {artifactId} FOR NO KEY UPDATE
            """).ToListAsync(cancellationToken);
        await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM replica_repair_operations
            WHERE "TenantId" = {tenantId.Value} AND "Id" = {operationId} FOR UPDATE
            """).ToListAsync(cancellationToken);
        var operation = await context.ReplicaRepairOperations.SingleAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);
        if (!operation.HasLease(leaseToken, now) || string.IsNullOrEmpty(operation.TargetKey)) return false;
        var artifact = await context.BackupArtifacts.Include(a => a.Replicas)
            .SingleAsync(a => a.TenantId == tenantId && a.Id == artifactId, cancellationToken);
        var target = StorageProviderTypes.External(operation.StorageProvider) && operation.StorageConnectionId != Guid.Empty
            ? operation.StorageConnectionId.ToString("D") : operation.StorageProvider;
        if (!artifact.Replicas.Any(r => r.StorageConnectionId == operation.StorageConnectionId && r.Key == operation.TargetKey))
        {
            var conflict = new BackupReplica(Guid.NewGuid(), tenantId, artifact.Id, operation.StorageProvider, target,
                operation.TargetKey, Math.Max(1, operation.TotalBytes), artifact.ArtifactChecksum, artifact.ChecksumAlgorithm,
                "Failed", "RepairTargetConflict", now, null, BackupStorageExecutionLocation.Backend, null,
                storageConnectionId: operation.StorageConnectionId);
            artifact.AddQuarantinedReplica(conflict);
            context.BackupReplicas.Add(conflict);
            ReplicaRepairVerification.RecordOrphanTransition(context, conflict, now, "target_conflict");
        }
        operation.Fail(leaseToken, ReplicaRepairFailureCodes.TargetConflict, "Target object conflicts with expected content; ownership requires reconciliation.", now);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<ReplicaRepairOperation?> ClaimDueRepairAsync(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken,
        TenantId? tenantId = null,
        bool backendExecutedOnly = false)
    {
        await using var context = open(null);
        await using var tx = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ClaimLockKey})", cancellationToken);

        if (await context.ReplicaRepairOperations.CountAsync(r => r.Status == ReplicaRepairStatus.InProgress, cancellationToken) >=
            ReplicaRepairLimits.MaxGlobalConcurrentRepairs)
            return null;

        var dueId = await context.Database.SqlQuery<Guid>($"""
            SELECT pending."Id" AS "Value" FROM replica_repair_operations pending
            WHERE pending."Status" = 'Pending' AND (pending."NextRetryAt" IS NULL OR pending."NextRetryAt" <= {now})
              AND ({tenantId == null} OR pending."TenantId" = {(tenantId == null ? Guid.Empty : tenantId.Value)})
              AND (NOT {backendExecutedOnly} OR (pending."StorageProvider" <> 'local' AND (pending."StorageProvider" NOT IN ('sftp', 'google-drive', 's3', 'smb')
                  OR EXISTS (
                      SELECT 1 FROM backup_replicas source
                      WHERE source."TenantId" = pending."TenantId" AND source."ArtifactId" = pending."ArtifactId" AND source."Id" = pending."SourceReplicaId"
                        AND source."StorageProvider" = 'central')
                  OR (pending."StorageProvider" IN ('s3', 'smb') AND EXISTS (
                      SELECT 1 FROM backup_replicas other
                      WHERE other."TenantId" = pending."TenantId" AND other."ArtifactId" = pending."ArtifactId" AND other."ExecutionLocation" = 'Backend'
                        AND other."Status" = 'Available' AND other."VerificationState" = 'Verified' AND other."StorageProvider" = 'central')))))
              AND (SELECT COUNT(*) FROM replica_repair_operations active
                   WHERE active."Status" = 'InProgress' AND active."TenantId" = pending."TenantId") < {ReplicaRepairLimits.MaxTenantConcurrentRepairs}
            ORDER BY COALESCE(pending."NextRetryAt", pending."CreatedAt") ASC, pending."Id"
            LIMIT 1
            FOR UPDATE OF pending SKIP LOCKED
            """).SingleOrDefaultAsync(cancellationToken);

        if (dueId == Guid.Empty) return null;

        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.Id == dueId, cancellationToken);

        if (operation is null || operation.Status != ReplicaRepairStatus.Pending) return null;

        if (operation.CancellationRequestedAt != null)
        {
            operation.CancelPending(now);
            await context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return null;
        }

        var leaseToken = Guid.NewGuid();
        operation.Claim(leaseToken, leaseOwner, now, leaseDuration);
        await context.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return operation;
    }

    public async Task<ReplicaRepairOperation?> ClaimAgentRepairAsync(
        AgentIdentity identity,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        var leaseOwner = ReplicaRepairOperation.AgentLeaseOwner(identity.AgentId.Value);
        await using var context = open(null);

        var agentId = identity.AgentId.Value;
        if (!await context.ReplicaRepairOperations.AnyAsync(r => r.TenantId == identity.TenantId && r.Status == ReplicaRepairStatus.Pending
                && (r.StorageProvider == StorageProviderTypes.Sftp || r.StorageProvider == StorageProviderTypes.GoogleDrive
                    || r.StorageProvider == StorageProviderTypes.S3 || r.StorageProvider == StorageProviderTypes.Smb
                    || r.StorageProvider == StorageProviderTypes.Local && context.BackupArtifacts.Any(artifact => artifact.TenantId == r.TenantId && artifact.Id == r.ArtifactId
                        && context.BackupRunAttempts.Any(attempt => attempt.TenantId == artifact.TenantId && attempt.Id == artifact.AttemptId && attempt.AgentId == identity.AgentId))
                    || context.BackupReplicas.Any(source => source.TenantId == r.TenantId && source.Id == r.SourceReplicaId
                        && source.ExecutionLocation == BackupStorageExecutionLocation.Agent && source.OwningAgentId == agentId))
                && (r.NextRetryAt == null || r.NextRetryAt <= now), cancellationToken)
            || !await context.AgentCapabilities.AsNoTracking().AnyAsync(record => record.TenantId == identity.TenantId && record.AgentId == identity.AgentId
                && record.Identifier == ReplicaLifecycleProtocol.Capability
                && record.Support == BackupPlatform.Domain.Capabilities.CapabilitySupport.Supported, cancellationToken))
            return null;

        await using var tx = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ClaimLockKey})", cancellationToken);

        if (await context.ReplicaRepairOperations.AnyAsync(r => r.Status == ReplicaRepairStatus.InProgress && r.LeaseOwner == leaseOwner
                && r.LeaseExpiresAt > now, cancellationToken))
            return null;
        if (await context.ReplicaRepairOperations.CountAsync(r => r.Status == ReplicaRepairStatus.InProgress, cancellationToken) >=
            ReplicaRepairLimits.MaxGlobalConcurrentRepairs)
            return null;

        var dueId = await context.Database.SqlQuery<Guid>($"""
            SELECT pending."Id" AS "Value" FROM replica_repair_operations pending
            WHERE pending."Status" = 'Pending' AND (pending."NextRetryAt" IS NULL OR pending."NextRetryAt" <= {now})
              AND pending."TenantId" = {identity.TenantId.Value}
              AND (
                  (pending."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb') AND EXISTS (SELECT 1 FROM backup_replicas source
                      WHERE source."TenantId" = pending."TenantId" AND source."ArtifactId" = pending."ArtifactId" AND source."Id" = pending."SourceReplicaId"
                        AND source."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb')))
                  OR (pending."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb') AND EXISTS (SELECT 1 FROM backup_replicas source
                      WHERE source."TenantId" = pending."TenantId" AND source."ArtifactId" = pending."ArtifactId" AND source."Id" = pending."SourceReplicaId"
                        AND source."ExecutionLocation" = 'Agent' AND source."OwningAgentId" = {agentId}))
                  OR (pending."StorageProvider" = 'local'
                      AND EXISTS (SELECT 1 FROM backup_replicas source
                          WHERE source."TenantId" = pending."TenantId" AND source."ArtifactId" = pending."ArtifactId" AND source."Id" = pending."SourceReplicaId"
                            AND source."StorageProvider" IN ('sftp', 'google-drive', 's3', 'smb'))
                      AND EXISTS (SELECT 1 FROM backup_artifacts artifact
                          JOIN backup_run_attempts attempt ON attempt."TenantId" = artifact."TenantId" AND attempt."Id" = artifact."AttemptId"
                          WHERE artifact."TenantId" = pending."TenantId" AND artifact."Id" = pending."ArtifactId" AND attempt."AgentId" = {agentId})))
              AND (SELECT COUNT(*) FROM replica_repair_operations active
                   WHERE active."Status" = 'InProgress' AND active."TenantId" = pending."TenantId") < {ReplicaRepairLimits.MaxTenantConcurrentRepairs}
            ORDER BY COALESCE(pending."NextRetryAt", pending."CreatedAt") ASC, pending."Id"
            LIMIT 1
            FOR UPDATE OF pending SKIP LOCKED
            """).SingleOrDefaultAsync(cancellationToken);
        if (dueId == Guid.Empty) return null;

        var operation = await context.ReplicaRepairOperations.SingleAsync(r => r.Id == dueId, cancellationToken);
        if (operation.Status != ReplicaRepairStatus.Pending) return null;
        if (operation.CancellationRequestedAt != null)
        {
            operation.CancelPending(now);
            await context.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return null;
        }

        operation.Claim(Guid.NewGuid(), leaseOwner, now, leaseDuration);
        await context.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return operation;
    }

    public async Task<bool> RequestCancellationAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var operation = await context.ReplicaRepairOperations.FromSqlInterpolated($"""
            SELECT *, xmin FROM replica_repair_operations
            WHERE "TenantId" = {tenantId.Value} AND "ArtifactId" = {artifactId} AND "Id" = {operationId}
            FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);

        if (operation is null || operation.IsTerminal) return false;

        operation.RequestCancellation(now);
        if (operation.Status == ReplicaRepairStatus.Pending)
            operation.CancelPending(now);

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> CancelOperationAsync(
        TenantId tenantId,
        Guid operationId,
        Guid leaseToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);
        var operation = await context.ReplicaRepairOperations
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operationId, cancellationToken);

        if (operation is null) return false;

        if (operation.HasLease(leaseToken, now))
        {
            operation.Cancel(leaseToken, now);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        if (operation.Status == ReplicaRepairStatus.Pending)
        {
            operation.CancelPending(now);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }
}
