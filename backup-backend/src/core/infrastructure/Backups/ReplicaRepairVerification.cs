using System.Collections.Concurrent;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class ReplicaRepairVerification(Func<TenantId?, PlatformDbContext> open)
{
    private const int DiscoveryScanLimit = 50;
    private static readonly TimeSpan AutomaticRefusalRetryInterval = TimeSpan.FromHours(1);

    private static readonly ConcurrentDictionary<(string Database, Guid Tenant), DiscoveryProgress> DiscoveryCursors = new();

    private sealed class DiscoveryProgress
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public DateTimeOffset? CreatedAt { get; set; }
        public Guid Id { get; set; }
    }

    public Task<ReplicaRepairAdmissionResult> AdmitRepairAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid? storageConnectionId,
        string? storageProvider,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        Guid? excludeOperationId = null) =>
        EvaluateRepairAsync(tenantId, artifactId, storageConnectionId, storageProvider, now, excludeOperationId, checkQuota: true, keptArtifacts: null, cancellationToken);

    public Task<ReplicaRepairAdmissionResult> RecheckAsync(ReplicaRepairOperation operation, CancellationToken cancellationToken) =>
        EvaluateRepairAsync(operation.TenantId, operation.ArtifactId,
            operation.StorageConnectionId == Guid.Empty ? null : operation.StorageConnectionId, operation.StorageProvider,
            operation.CreatedAt, excludeOperationId: null, checkQuota: false, keptArtifacts: null, cancellationToken);

    private async Task<ReplicaRepairAdmissionResult> EvaluateRepairAsync(
        TenantId tenantId,
        Guid artifactId,
        Guid? storageConnectionId,
        string? storageProvider,
        DateTimeOffset now,
        Guid? excludeOperationId,
        bool checkQuota,
        IReadOnlySet<Guid>? keptArtifacts,
        CancellationToken cancellationToken)
    {
        await using var context = open(tenantId);

        var artifact = await context.BackupArtifacts
            .Include(a => a.Replicas)
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == artifactId, cancellationToken);

        if (artifact is null)
            return new(false, "artifact_not_found", "Artifact not found.");

        if (artifact.State == BackupArtifactState.Deleted)
            return new(false, "artifact_deleted", "Artifact has already been deleted.");

        if (await context.WorkspaceFences.AsNoTracking().AnyAsync(fence => fence.WorkspaceId == tenantId, cancellationToken))
            return new(false, WorkspaceFenceRefusal.StorageMoving, WorkspaceFenceRefusal.StorageMovingMessage);

        var attempt = await context.BackupRunAttempts
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == artifact.AttemptId, cancellationToken);

        if (attempt is null)
            return new(false, "attempt_not_found", "Backup attempt not found.");

        var run = await context.BackupRuns
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == attempt.RunId, cancellationToken);

        if (run is null)
            return new(false, "run_not_found", "Backup run not found.");

        var job = await context.BackupJobs.AsNoTracking()
            .SingleOrDefaultAsync(j => j.TenantId == tenantId && j.Id == run.JobId, cancellationToken);

        if (job is null)
            return new(false, "job_not_found", "Backup job not found.");

        if (NeedsRetentionDecision(artifact, now, job.RetentionPolicy)
            && !(keptArtifacts ?? await RetentionDecision.KeptByRecordedCopiesAsync(context, tenantId, run.JobId, [artifact.Id], now, cancellationToken))
                .Contains(artifact.Id))
            return new(false, ReplicaRepairFailureCodes.ArtifactExpired, "Artifact has expired and cannot be repaired.");

        var snapshotDestinations = run.Configuration.Destinations;

        BackupDestination? targetDestination = null;
        if (storageConnectionId is { } connId && connId != Guid.Empty)
        {
            targetDestination = snapshotDestinations.FirstOrDefault(d => d.StorageConnectionId == connId);
        }
        else if (!string.IsNullOrWhiteSpace(storageProvider))
        {
            targetDestination = snapshotDestinations.FirstOrDefault(d => string.Equals(d.StorageProvider, storageProvider, StringComparison.OrdinalIgnoreCase));
        }

        if (targetDestination is null)
            return new(false, "unauthorized_destination", "Target destination is not part of the backup run snapshot.");

        StorageConnection? connection = null;
        if (targetDestination.StorageConnectionId is { } targetConnId && targetConnId != Guid.Empty)
        {
            connection = await context.StorageConnections
                .AsNoTracking()
                .SingleOrDefaultAsync(c => c.TenantId == tenantId && c.Id == targetConnId, cancellationToken);

            if (connection is null)
                return new(false, "storage_connection_not_found", "Storage connection not found.");

            if (!connection.EffectiveEnabled)
                return new(false, "storage_connection_disabled", "Storage connection is disabled.");
        }

        var isAlreadyVerified = artifact.Replicas.Any(r =>
            ((targetDestination.StorageConnectionId != null && targetDestination.StorageConnectionId != Guid.Empty)
                ? r.StorageConnectionId == targetDestination.StorageConnectionId
                : string.Equals(r.StorageProvider, targetDestination.StorageProvider, StringComparison.OrdinalIgnoreCase))
            && r.VerificationState == "Verified"
            && r.Status != BackupReplicaStatus.Deleted);

        if (isAlreadyVerified)
            return new(false, ReplicaRepairFailureCodes.AlreadyVerified, "Target destination already has a live verified replica.");

        var effectiveConnectionId = targetDestination.StorageConnectionId ?? Guid.Empty;
        var hasActiveRepair = await context.ReplicaRepairOperations
            .AnyAsync(r => r.TenantId == tenantId && r.ArtifactId == artifactId && r.StorageConnectionId == effectiveConnectionId
                && (excludeOperationId == null || r.Id != excludeOperationId)
                && (r.Status == ReplicaRepairStatus.Pending || r.Status == ReplicaRepairStatus.InProgress), cancellationToken);

        if (hasActiveRepair)
            return new(false, "repair_already_in_progress", "A repair is already in progress for this destination.");

        var allCandidateSources = ReplicaRepairSourceEvaluator.SelectCandidateSources(artifact, now);
        var candidateSources = allCandidateSources.Where(source =>
            !((targetDestination.StorageConnectionId != null && targetDestination.StorageConnectionId != Guid.Empty)
                ? source.StorageConnectionId == targetDestination.StorageConnectionId
                : string.Equals(source.StorageProvider, targetDestination.StorageProvider, StringComparison.OrdinalIgnoreCase))
            && (targetDestination.StorageProvider != StorageProviderTypes.Local
                || source.ExecutionLocation == BackupStorageExecutionLocation.Backend && StorageProviderTypes.External(source.StorageProvider))).ToList();

        if (candidateSources.Count == 0)
            return new(false, ReplicaRepairFailureCodes.NoVerifiedSourceAvailable, "No healthy, verified source replica is available for repair.");

        var selectedSource = candidateSources[0];

        if (!checkQuota)
            return new(true, null, null, artifact, targetDestination, selectedSource, candidateSources);

        BackupAdmissionDecision quotaDecision;
        if (excludeOperationId is { } ownId)
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var locked = await context.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM replica_repair_operations
                WHERE "TenantId" = {tenantId.Value} AND "Id" = {ownId}
                FOR UPDATE
                """).ToListAsync(cancellationToken);
            if (locked.Count > 0)
            {
                var own = await context.ReplicaRepairOperations.SingleAsync(r => r.TenantId == tenantId && r.Id == ownId, cancellationToken);
                if (!own.IsTerminal)
                {
                    quotaDecision = await ReplicaRepairPersistence.ReserveQuotaAsync(context, own, now, cancellationToken);
                    if (quotaDecision.Allowed)
                    {
                        await context.SaveChangesAsync(cancellationToken);
                    }
                    await transaction.CommitAsync(cancellationToken);
                }
                else
                {
                    await transaction.CommitAsync(cancellationToken);
                    quotaDecision = BackupAdmissionDecision.Admitted;
                }
            }
            else
            {
                await transaction.CommitAsync(cancellationToken);
                quotaDecision = BackupAdmissionDecision.Admitted;
            }
        }
        else
        {
            quotaDecision = await PostgreSqlBackupAdmissionPolicy.AdmitReplicaRepairAsync(
                context, tenantId, artifact, targetDestination.StorageProvider, effectiveConnectionId, connection, now, cancellationToken);
        }
        if (!quotaDecision.Allowed)
            return ReplicaRepairPersistence.Denied(quotaDecision);

        return new(true, null, null, artifact, targetDestination, selectedSource, candidateSources);
    }

    private static bool NeedsRetentionDecision(BackupArtifact artifact, DateTimeOffset now, BackupRetentionPolicy retention) =>
        artifact.HasExpired(now, retention) && artifact.RetentionPinnedAt is null;

    private async Task<IReadOnlySet<Guid>> KeptAmongExpiredAsync(PlatformDbContext context, IReadOnlyCollection<BackupArtifact> candidates,
        IReadOnlyDictionary<Guid, BackupRetentionPolicy> policies, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var artifacts = candidates.ToDictionary(candidate => candidate.Id);
        var expiredIds = artifacts.Keys.Where(id => policies.TryGetValue(id, out var policy) && NeedsRetentionDecision(artifacts[id], now, policy)).ToArray();
        var kept = new HashSet<Guid>();
        if (expiredIds.Length == 0) return kept;
        var owners = await (from artifact in context.BackupArtifacts.AsNoTracking()
                            join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                            join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                            where expiredIds.Contains(artifact.Id)
                            select new { artifact.Id, artifact.TenantId, run.JobId }).ToListAsync(cancellationToken);
        foreach (var job in owners.GroupBy(owner => (owner.TenantId, owner.JobId)))
        {
            await using var tenantContext = open(job.Key.TenantId);
            kept.UnionWith(await RetentionDecision.KeptByRecordedCopiesAsync(tenantContext, job.Key.TenantId, job.Key.JobId,
                job.Select(owner => owner.Id).ToArray(), now, cancellationToken));
        }
        return kept;
    }

    public async Task RecordRepairOrphanAsync(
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
        bool quarantine = false)
    {
        await using var context = open(tenantId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_artifacts
            WHERE "TenantId" = {tenantId.Value} AND "Id" = {artifactId} FOR NO KEY UPDATE
            """).ToListAsync(cancellationToken);
        var artifact = await context.BackupArtifacts
            .Include(a => a.Replicas)
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Id == artifactId, cancellationToken);

        if (artifact is null) return;

        var existing = artifact.Replicas.FirstOrDefault(r => r.TenantId == tenantId && r.StorageConnectionId == storageConnectionId && r.Key == key)
            ?? await context.BackupReplicas.FirstOrDefaultAsync(r => r.TenantId == tenantId && r.StorageConnectionId == storageConnectionId && r.Key == key, cancellationToken);
        if (existing is not null)
        {
            if (existing.VerificationState != "Verified")
            {
                if (quarantine)
                {
                    if (existing.Status == BackupReplicaStatus.Available)
                    {
                        existing.Quarantine();
                        RecordOrphanTransition(context, existing, now, "target_conflict");
                    }
                }
                else if (existing.Status != BackupReplicaStatus.DeletePending)
                {
                    existing.ReopenOrphan(now);
                    RecordOrphanTransition(context, existing, now, "cleanup_unconfirmed");
                }
            }
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        var local = storageProvider == StorageProviderTypes.Local;
        var owner = local
            ? (await context.BackupRunAttempts.AsNoTracking().SingleAsync(a => a.TenantId == tenantId && a.Id == artifact.AttemptId, cancellationToken)).AgentId.Value
            : (Guid?)null;
        var orphan = new BackupReplica(
            Guid.NewGuid(),
            tenantId,
            artifactId,
            storageProvider,
            storageTarget,
            key,
            Math.Max(1, sizeBytes),
            checksum,
            "sha256",
            "Failed",
            quarantine ? "RepairTargetConflict" : "RepairCleanupFailed",
            now,
            verifiedAt: null,
            local ? BackupStorageExecutionLocation.Agent : BackupStorageExecutionLocation.Backend,
            owningAgentId: owner,
            storageConnectionId: storageConnectionId);

        if (quarantine)
            artifact.AddQuarantinedReplica(orphan);
        else
            artifact.AddOrphanReplica(orphan, now);

        if (!context.BackupReplicas.Local.Contains(orphan) && !await context.BackupReplicas.AnyAsync(r => r.Id == orphan.Id, cancellationToken))
        {
            context.BackupReplicas.Add(orphan);
        }
        RecordOrphanTransition(context, orphan, now, quarantine ? "target_conflict" : "cleanup_unconfirmed");
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<int> RecoverStaleRepairsAsync(
        DateTimeOffset now,
        TimeSpan initialRetryDelay,
        CancellationToken cancellationToken)
    {
        await using var scan = open(null);
        var stale = await scan.ReplicaRepairOperations.AsNoTracking()
            .Where(r => r.Status == ReplicaRepairStatus.InProgress && r.LeaseExpiresAt <= now)
            .OrderBy(r => r.LeaseExpiresAt).Take(50)
            .Select(r => new { r.Id, r.TenantId, r.ArtifactId }).ToListAsync(cancellationToken);
        var count = 0;
        foreach (var candidate in stale)
        {
            await using var context = open(null);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await context.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM backup_artifacts
                WHERE "TenantId" = {candidate.TenantId.Value} AND "Id" = {candidate.ArtifactId} FOR NO KEY UPDATE
                """).ToListAsync(cancellationToken);
            var locked = await context.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM replica_repair_operations
                WHERE "TenantId" = {candidate.TenantId.Value} AND "Id" = {candidate.Id} FOR UPDATE SKIP LOCKED
                """).ToListAsync(cancellationToken);
            if (locked.Count == 0) continue;
            var op = await context.ReplicaRepairOperations.SingleAsync(r => r.TenantId == candidate.TenantId && r.Id == candidate.Id, cancellationToken);
            if (op.Status != ReplicaRepairStatus.InProgress || op.LeaseExpiresAt > now) continue;
            if (!string.IsNullOrEmpty(op.TargetKey))
            {
                var artifact = await context.BackupArtifacts.Include(a => a.Replicas)
                    .SingleAsync(a => a.TenantId == op.TenantId && a.Id == op.ArtifactId, cancellationToken);
                if (!artifact.Replicas.Any(r => r.StorageConnectionId == op.StorageConnectionId && r.Key == op.TargetKey))
                {
                    var orphan = new BackupReplica(Guid.NewGuid(), op.TenantId, op.ArtifactId, op.StorageProvider,
                        StorageProviderTypes.External(op.StorageProvider) && op.StorageConnectionId != Guid.Empty
                            ? op.StorageConnectionId.ToString("D") : op.StorageProvider,
                        op.TargetKey, Math.Max(1, op.TotalBytes), artifact.ArtifactChecksum, artifact.ChecksumAlgorithm,
                        "Failed", "RepairCrashRecovery", now, null, BackupStorageExecutionLocation.Backend, null,
                        storageConnectionId: op.StorageConnectionId);
                    var ownedName = op.LeaseToken is { } token ? ManagedBackupLayout.RepairFileName(op.Id, token) : null;
                    if (ownedName is not null && (op.TargetKey == ownedName || op.TargetKey.EndsWith($"/{ownedName}", StringComparison.Ordinal)))
                        artifact.AddOrphanReplica(orphan, now);
                    else
                        artifact.AddQuarantinedReplica(orphan);
                    context.BackupReplicas.Add(orphan);
                    RecordOrphanTransition(context, orphan, now, "lease_expired");
                }
            }
            if (op.CancellationRequestedAt != null)
                op.CancelStale(now);
            else if (op.AttemptCount < op.MaxAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(3600, initialRetryDelay.TotalSeconds * Math.Pow(2, Math.Max(0, op.AttemptCount - 1))));
                op.RecoverStale("lease_expired", "Repair lease expired before completion; recovery retry scheduled.", now + delay, now);
            }
            else
                op.MarkStaleFailed("lease_expired", "Repair lease expired and maximum retry attempts exhausted.", now);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            count++;
        }
        return count;
    }

    internal static void RecordOrphanTransition(PlatformDbContext context, BackupReplica replica, DateTimeOffset now, string reason) =>
        context.RecordAudit(AuditEvent.Record(
            now, UserId.System, AuditActorKind.System,
            replica.Status == BackupReplicaStatus.Quarantined ? AuditActions.BackupReplicaQuarantined : AuditActions.BackupReplicaOrphanRecorded,
            replica.TenantId, "backup_replica", replica.Id.ToString("D"),
            new Dictionary<string, object?>
            {
                ["artifactId"] = replica.ArtifactId.ToString("D"),
                ["storageConnectionId"] = replica.StorageConnectionId.ToString("D"),
                ["result"] = replica.Status == BackupReplicaStatus.Quarantined ? "quarantined" : "delete_pending",
                ["reason"] = reason
            }));

    public async Task<IReadOnlyList<ReplicaRepairOperation>> DiscoverEligibleRepairsAsync(
        DateTimeOffset now,
        int maxBatch,
        CancellationToken cancellationToken,
        TenantId? tenantId = null)
    {
        if (maxBatch <= 0) return [];
        await using var context = open(null);
        var connection = context.Database.GetDbConnection();
        var progress = DiscoveryCursors.GetOrAdd(
            ($"{connection.DataSource}/{connection.Database}", tenantId?.Value ?? Guid.Empty), _ => new DiscoveryProgress());
        await progress.Gate.WaitAsync(cancellationToken);
        try
        {
            var scopeId = tenantId?.Value ?? Guid.Empty;
            var hasCursor = progress.CreatedAt.HasValue;
            var cursorTime = progress.CreatedAt ?? now;
            var cursorId = progress.Id;
            var candidates = await context.BackupArtifacts.FromSqlInterpolated($"""
                SELECT artifact.*, artifact.xmin
                FROM backup_artifacts artifact
                JOIN backup_run_attempts attempt ON attempt."TenantId" = artifact."TenantId" AND attempt."Id" = artifact."AttemptId"
                JOIN backup_runs run ON run."TenantId" = attempt."TenantId" AND run."Id" = attempt."RunId"
                WHERE ({scopeId} = '00000000-0000-0000-0000-000000000000'::uuid OR artifact."TenantId" = {scopeId})
                    AND artifact."AcceptedAt" IS NOT NULL
                    AND attempt."Status" IN (4, 5, 6, 7)
                    AND (NOT {hasCursor} OR (artifact."CreatedAt", artifact."Id") < ({cursorTime}, {cursorId}))
                    AND EXISTS (
                        SELECT 1 FROM backup_replicas source
                        WHERE source."TenantId" = artifact."TenantId" AND source."ArtifactId" = artifact."Id"
                            AND source."VerificationState" = 'Verified' AND source."VerifiedAt" IS NOT NULL
                            AND source."Status" = 'Available' AND source."ExecutionLocation" = 'Backend'
                            AND (source."DeleteLeaseExpiresAt" IS NULL OR source."DeleteLeaseExpiresAt" <= {now})
                            AND source."DeleteNextAttemptAt" IS NULL)
                    AND EXISTS (
                        SELECT 1 FROM jsonb_array_elements(run."Configuration"->'Destinations') destination
                        WHERE (COALESCE((destination->>'StorageConnectionId')::uuid, '00000000-0000-0000-0000-000000000000'::uuid)
                            = '00000000-0000-0000-0000-000000000000'::uuid OR EXISTS (
                                SELECT 1 FROM storage_connections target
                                WHERE target."TenantId" = artifact."TenantId" AND target."Id" = (destination->>'StorageConnectionId')::uuid
                                    AND target."Enabled" AND NOT target."AdministrativelyDisabled"))
                            AND NOT EXISTS (
                            SELECT 1 FROM backup_replicas replica
                            WHERE replica."TenantId" = artifact."TenantId" AND replica."ArtifactId" = artifact."Id"
                                AND replica."VerificationState" = 'Verified' AND replica."Status" <> 'Deleted'
                                AND CASE WHEN COALESCE((destination->>'StorageConnectionId')::uuid, '00000000-0000-0000-0000-000000000000'::uuid)
                                    <> '00000000-0000-0000-0000-000000000000'::uuid
                                    THEN replica."StorageConnectionId" = (destination->>'StorageConnectionId')::uuid
                                    ELSE lower(replica."StorageProvider") = lower(destination->>'StorageProvider') END)
                            AND NOT EXISTS (
                                SELECT 1 FROM replica_repair_operations repair
                                WHERE repair."TenantId" = artifact."TenantId" AND repair."ArtifactId" = artifact."Id"
                                    AND repair."StorageConnectionId" = COALESCE((destination->>'StorageConnectionId')::uuid,
                                        '00000000-0000-0000-0000-000000000000'::uuid)))
                ORDER BY artifact."CreatedAt" DESC, artifact."Id" DESC
                LIMIT {DiscoveryScanLimit}
                """).AsNoTracking().ToListAsync(cancellationToken);


            var refusalScopeId = tenantId?.Value ?? Guid.Empty;
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM replica_repair_refusals refusal
                WHERE ({refusalScopeId} = '00000000-0000-0000-0000-000000000000'::uuid OR refusal."TenantId" = {refusalScopeId})
                    AND NOT EXISTS (
                        SELECT 1 FROM backup_artifacts artifact
                        JOIN backup_run_attempts attempt ON attempt."TenantId" = artifact."TenantId" AND attempt."Id" = artifact."AttemptId"
                        JOIN backup_runs run ON run."TenantId" = attempt."TenantId" AND run."Id" = attempt."RunId"
                        WHERE artifact."TenantId" = refusal."TenantId" AND artifact."Id" = refusal."ArtifactId"
                            AND EXISTS (
                                SELECT 1 FROM jsonb_array_elements(run."Configuration"->'Destinations') destination
                                WHERE COALESCE((destination->>'StorageConnectionId')::uuid, '00000000-0000-0000-0000-000000000000'::uuid) = refusal."StorageConnectionId"
                                    AND destination->>'StorageProvider' = refusal."StorageProvider"))
                """, cancellationToken);
            var candidateIds = candidates.Select(candidate => candidate.Id).ToArray();
            var refusalRows = tenantId is { } scope
                ? await context.ReplicaRepairRefusals.AsNoTracking()
                    .Where(r => r.TenantId == scope && candidateIds.Contains(r.ArtifactId)).ToListAsync(cancellationToken)
                : await context.ReplicaRepairRefusals.AsNoTracking()
                    .Where(r => candidateIds.Contains(r.ArtifactId)).ToListAsync(cancellationToken);
            var refusalsByDestination = refusalRows.ToDictionary(r => (r.ArtifactId, r.StorageConnectionId, r.StorageProvider));

            var policies = await (from artifact in context.BackupArtifacts.AsNoTracking()
                                  join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                                  join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                                  join job in context.BackupJobs.AsNoTracking() on new { run.JobId, run.TenantId } equals new { JobId = job.Id, job.TenantId }
                                  where candidateIds.Contains(artifact.Id)
                                  select new { artifact.Id, job.RetentionPolicy }).ToDictionaryAsync(row => row.Id, row => row.RetentionPolicy, cancellationToken);
            var kept = await KeptAmongExpiredAsync(context, candidates, policies, now, cancellationToken);

            var created = new List<ReplicaRepairOperation>();
            var examined = 0;
            foreach (var candidate in candidates)
            {
                if (created.Count >= maxBatch) break;
                progress.CreatedAt = candidate.CreatedAt;
                progress.Id = candidate.Id;
                examined++;
                if (policies.TryGetValue(candidate.Id, out var policy) && NeedsRetentionDecision(candidate, now, policy) && !kept.Contains(candidate.Id)) continue;
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
                var locked = await context.Database.SqlQuery<Guid>($"""
                    SELECT "Id" AS "Value" FROM backup_artifacts
                    WHERE "TenantId" = {candidate.TenantId.Value} AND "Id" = {candidate.Id}
                    FOR NO KEY UPDATE SKIP LOCKED
                    """).ToListAsync(cancellationToken);
                if (locked.Count == 0) continue;
                var artifact = await context.BackupArtifacts.AsNoTracking().Include(a => a.Replicas)
                    .SingleAsync(a => a.TenantId == candidate.TenantId && a.Id == candidate.Id, cancellationToken);
                var attempt = await context.BackupRunAttempts.AsNoTracking()
                    .SingleAsync(a => a.TenantId == artifact.TenantId && a.Id == artifact.AttemptId, cancellationToken);
                if (!attempt.IsTerminal) continue;
                var run = await context.BackupRuns.AsNoTracking()
                    .SingleAsync(r => r.TenantId == artifact.TenantId && r.Id == attempt.RunId, cancellationToken);

                foreach (var destination in run.Configuration.Destinations)
                {
                    if (created.Count >= maxBatch) break;
                    var destinationId = destination.StorageConnectionId ?? Guid.Empty;
                    if (await context.ReplicaRepairOperations.AnyAsync(r => r.TenantId == artifact.TenantId
                        && r.ArtifactId == artifact.Id && r.StorageConnectionId == destinationId, cancellationToken)) continue;
                    var alreadyVerified = artifact.Replicas.Any(r => ((destination.StorageConnectionId is { } verifiedConnection && verifiedConnection != Guid.Empty)
                        ? r.StorageConnectionId == verifiedConnection
                        : string.Equals(r.StorageProvider, destination.StorageProvider, StringComparison.OrdinalIgnoreCase))
                        && r.VerificationState == "Verified" && r.Status != BackupReplicaStatus.Deleted);
                    if (alreadyVerified)
                    {
                        if (refusalsByDestination.ContainsKey((artifact.Id, destinationId, destination.StorageProvider)))
                        {
                            var stale = await context.ReplicaRepairRefusals.SingleOrDefaultAsync(r => r.TenantId == artifact.TenantId && r.ArtifactId == artifact.Id
                                && r.StorageConnectionId == destinationId && r.StorageProvider == destination.StorageProvider, cancellationToken);
                            if (stale is not null)
                            {
                                context.ReplicaRepairRefusals.Remove(stale);
                                await context.SaveChangesAsync(cancellationToken);
                            }
                        }
                        continue;
                    }
                    if (refusalsByDestination.TryGetValue((artifact.Id, destinationId, destination.StorageProvider), out var refusal)
                        && refusal.RefusedAt > now - AutomaticRefusalRetryInterval) continue;
                    var admission = await EvaluateRepairAsync(artifact.TenantId, artifact.Id, destination.StorageConnectionId,
                        destination.StorageProvider, now, excludeOperationId: null, checkQuota: false, kept, cancellationToken);
                    if (!admission.Allowed || admission.SelectedSource is null)
                    {
                        if (admission.DenialCode is { } denialCode && denialCode is not (ReplicaRepairFailureCodes.AlreadyVerified or "repair_already_in_progress"))
                        {
                            await ReplicaRepairPersistence.UpsertAutomaticRefusalAsync(context, artifact.TenantId, artifact.Id, destinationId,
                                destination.StorageProvider, denialCode, now, cancellationToken);
                            await context.SaveChangesAsync(cancellationToken);
                        }
                        continue;
                    }
                    var lockedSources = await context.Database.SqlQuery<Guid>($"""
                        SELECT "Id" AS "Value" FROM backup_replicas
                        WHERE "TenantId" = {artifact.TenantId.Value} AND "ArtifactId" = {artifact.Id}
                            AND "Id" = {admission.SelectedSource.Id} FOR UPDATE SKIP LOCKED
                        """).ToListAsync(cancellationToken);
                    if (lockedSources.Count == 0) continue;
                    var source = await context.BackupReplicas.AsNoTracking()
                        .SingleAsync(r => r.TenantId == artifact.TenantId && r.Id == admission.SelectedSource.Id, cancellationToken);
                    if (!ReplicaRepairSourceEvaluator.IsEligibleSource(source, now)
                        || source.ExecutionLocation != BackupStorageExecutionLocation.Backend) continue;
                    var operation = new ReplicaRepairOperation(Guid.NewGuid(), artifact.TenantId, artifact.Id, destinationId,
                        destination.StorageProvider, source.Id, now, totalBytes: artifact.SizeBytes, maxAttempts: 5, nextRetryAt: now);
                    var quota = await ReplicaRepairPersistence.ReserveQuotaAsync(context, operation, now, cancellationToken);
                    if (!quota.Allowed)
                    {
                        if (quota.DenialCode is { } denialCode)
                        {
                            await ReplicaRepairPersistence.UpsertAutomaticRefusalAsync(context, artifact.TenantId, artifact.Id, destinationId,
                                destination.StorageProvider, denialCode, now, cancellationToken);
                            await context.SaveChangesAsync(cancellationToken);
                        }
                        continue;
                    }
                    var refusalRow = await context.ReplicaRepairRefusals.SingleOrDefaultAsync(r => r.TenantId == artifact.TenantId && r.ArtifactId == artifact.Id
                        && r.StorageConnectionId == destinationId && r.StorageProvider == destination.StorageProvider, cancellationToken);
                    if (refusalRow is not null) context.ReplicaRepairRefusals.Remove(refusalRow);
                    context.ReplicaRepairOperations.Add(operation);
                    await context.SaveChangesAsync(cancellationToken);
                    created.Add(operation);
                }
                await transaction.CommitAsync(cancellationToken);
                context.ChangeTracker.Clear();
            }
            if (examined == candidates.Count && candidates.Count < DiscoveryScanLimit)
                progress.CreatedAt = null;
            return created;
        }
        finally
        {
            progress.Gate.Release();
        }
    }
}
