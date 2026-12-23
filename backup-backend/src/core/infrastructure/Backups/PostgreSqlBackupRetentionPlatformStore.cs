using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Domain.Storage;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlBackupRetentionPlatformStore(DbContextOptions<PlatformDbContext> options, BackupRetentionOptions? retention = null) : IBackupRetentionPlatformStore
{
    public async Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await RetentionArtifacts.GetAsync(context, tenantId, artifactId, cancellationToken);
    }

    private readonly BackupRetentionOptions retentionOptions = retention ?? new BackupRetentionOptions();

    private const int MaxScanBatch = 1000;

    private const int MaxClaimBatch = 500;

    private const int LookupChunk = 500;

    private const int MaxPrunePerCall = 10_000;

    public async Task<BackupRetentionApplication> ApplyExpiredRetentionAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken, RetentionCursor? after = null)
    {
        now = now.ToUniversalTime();
        await using var scan = PlatformOperationsDbContext.Create(options);
        var ids = await RetentionCandidatesAsync(scan, now, Math.Clamp(limit, 1, MaxScanBatch), after, cancellationToken);
        var candidates = await (from artifact in scan.BackupArtifacts.AsNoTracking()
                                join attempt in scan.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                                join run in scan.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                                where ids.Contains(artifact.Id)
                                select new { artifact.TenantId, artifact.Id, run.JobId, ExpiresAt = artifact.RetentionExpiresAt!.Value })
            .ToListAsync(cancellationToken);
        var moved = 0;
        foreach (var group in candidates.GroupBy(candidate => new { candidate.TenantId, candidate.JobId }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var context = PlatformOperationsDbContext.Create(options);
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
                await RetentionArtifacts.LockRetentionAsync(context, group.Key.TenantId, cancellationToken);
                var artifacts = new List<BackupArtifact>();
                foreach (var id in group.Select(candidate => candidate.Id).Order())
                {
                    if (!await RetentionArtifacts.LockArtifactAsync(context, group.Key.TenantId, id, skipLocked: true, cancellationToken)) continue;
                    var artifact = await context.BackupArtifacts.Include(entity => entity.Replicas)
                        .SingleOrDefaultAsync(entity => entity.TenantId == group.Key.TenantId && entity.Id == id, cancellationToken);
                    if (artifact is not null && artifact.RetentionAppliedAt is null && artifact.RetentionPinnedAt is null && artifact.HasExpired(now)) artifacts.Add(artifact);
                }
                if (artifacts.Count == 0) continue;
                var requested = artifacts.SelectMany(artifact => artifact.Replicas)
                    .Where(replica => replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified")
                    .Select(replica => replica.Id).ToArray();
                var approved = requested.Length == 0 ? new HashSet<Guid>()
                    : await RetentionDeletionGate.ApproveAsync(context, group.Key.TenantId, group.Key.JobId, requested, RetentionStage.Mark, now, null, cancellationToken);
                foreach (var artifact in artifacts)
                {
                    var previouslyApplied = artifact.RetentionAppliedAt;
                    var applied = artifact.ApplyRetention(now, approved);
                    if (applied > 0 || (previouslyApplied is null && artifact.RetentionAppliedAt is not null))
                        context.RecordAudit(AuditEvent.Record(
                            now, UserId.System, AuditActorKind.System, AuditActions.BackupArtifactRetentionApplied, artifact.TenantId,
                            "backup_artifact", artifact.Id.ToString("D"),
                            new Dictionary<string, object?>
                            {
                                ["result"] = applied > 0 ? "delete_pending" : "no_available_replicas",
                                ["reason"] = "RetentionExpired",
                                ["replicasMoved"] = applied
                            }));
                    moved += applied;
                }
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
            }
            catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception))
            {
            }
        }
        var last = candidates.OrderBy(candidate => candidate.ExpiresAt).ThenBy(candidate => candidate.Id).LastOrDefault();
        return new BackupRetentionApplication(candidates.Count, moved, last is null ? null : new RetentionCursor(last.ExpiresAt, last.Id));
    }

    private static Task<List<Guid>> RetentionCandidatesAsync(PlatformDbContext context, DateTimeOffset now, int limit, RetentionCursor? after, CancellationToken cancellationToken)
    {
        var afterExpiry = after?.ExpiresAt ?? DateTimeOffset.UnixEpoch;
        var afterId = after?.ArtifactId ?? Guid.Empty;
        return context.Database.SqlQuery<Guid>($"""
            WITH newest AS (
                SELECT DISTINCT ON (run."TenantId", run."JobId") artifact."Id"
                FROM backup_artifacts artifact
                JOIN backup_run_attempts attempt ON attempt."Id" = artifact."AttemptId" AND attempt."TenantId" = artifact."TenantId"
                JOIN backup_runs run ON run."Id" = attempt."RunId" AND run."TenantId" = attempt."TenantId"
                WHERE attempt."Status" = {(int)BackupStatus.Succeeded} AND EXISTS (
                    SELECT 1 FROM backup_replicas replica WHERE replica."TenantId" = artifact."TenantId"
                        AND replica."ArtifactId" = artifact."Id" AND replica."Status" = 'Available'
                        AND replica."VerificationState" = 'Verified')
                ORDER BY run."TenantId", run."JobId", COALESCE(artifact."AcceptedAt", artifact."CreatedAt") DESC, artifact."Id" DESC
            )
            SELECT artifact."Id" AS "Value" FROM backup_artifacts artifact
            WHERE NOT (EXISTS (SELECT 1 FROM newest WHERE newest."Id" = artifact."Id")
                    AND (SELECT count(*) FROM backup_replicas replica WHERE replica."ArtifactId" = artifact."Id" AND replica."TenantId" = artifact."TenantId"
                        AND replica."Status" = 'Available' AND replica."VerificationState" = 'Verified') <= 1)
              AND artifact."RetentionExpiresAt" <= {now} AND artifact."RetentionPinnedAt" IS NULL AND artifact."RetentionAppliedAt" IS NULL
              AND (artifact."RetentionExpiresAt", artifact."Id") > ({afterExpiry}, {afterId})
            ORDER BY artifact."RetentionExpiresAt", artifact."Id"
            LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimDueDeletionsAsync(string owner, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken cancellationToken,
        bool dispatchExternalToAgents = false, Func<BackupReplica, CancellationToken, Task<bool>>? isStored = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        now = now.ToUniversalTime();
        var take = Math.Clamp(limit, 1, MaxClaimBatch);
        List<Guid> due;
        await using (var scan = PlatformOperationsDbContext.Create(options))
        {
            due = await DueAsync(scan, now, take, null, dispatchExternalToAgents, cancellationToken);
        }
        if (due.Count == 0) return [];
        List<DueReplica> rows;
        await using (var scan = PlatformOperationsDbContext.Create(options))
        {
            rows = await (from replica in scan.BackupReplicas.AsNoTracking()
                          join artifact in scan.BackupArtifacts.AsNoTracking() on new { Id = replica.ArtifactId, replica.TenantId } equals new { artifact.Id, artifact.TenantId }
                          join attempt in scan.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                          join run in scan.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                          where due.Contains(replica.Id)
                          select new DueReplica(replica.Id, replica.TenantId, replica.ArtifactId, run.JobId)).ToListAsync(cancellationToken);
        }
        var position = due.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var claimed = new List<ClaimedReplicaDeletion>(rows.Count);
        foreach (var group in rows.OrderBy(row => position[row.ReplicaId]).GroupBy(row => (row.TenantId, row.JobId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            claimed.AddRange(await ClaimJobAsync(group.Key.TenantId, group.Key.JobId, [.. group], owner, now, lease, dispatchExternalToAgents, isStored, cancellationToken));
        }
        return claimed;
    }

    private sealed record DueReplica(Guid ReplicaId, TenantId TenantId, Guid ArtifactId, Guid JobId);

    private static Task<List<Guid>> DueAsync(PlatformDbContext context, DateTimeOffset now, int take, Guid[]? among, bool dispatchExternalToAgents,
        CancellationToken cancellationToken) =>
        context.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM backup_replicas
            WHERE (CAST({among} AS uuid[]) IS NULL OR "Id" = ANY({among})) AND (("Status" = 'DeletePending' AND "DeleteAfter" <= {now})
               OR ("Status" = 'DeleteFailed' AND "DeleteNextAttemptAt" <= {now})
               OR ("Status" = 'Deleting' AND ("DeleteLeaseExpiresAt" <= {now}
                   OR ("DeleteLeaseToken" IS NULL AND "DeleteNextAttemptAt" <= {now}
                       AND ("ExecutionLocation" = 'Agent' OR ({dispatchExternalToAgents} AND "StorageProvider" IN ('sftp', 'google-drive')))))))
              AND NOT EXISTS (SELECT 1 FROM restore_replica_pins pin WHERE pin."ReplicaId" = backup_replicas."Id" AND pin."ReleasedAt" IS NULL)
              AND NOT EXISTS (SELECT 1 FROM replica_repair_operations repair WHERE repair."SourceReplicaId" = backup_replicas."Id" AND repair."TenantId" = backup_replicas."TenantId" AND repair."Status" IN ('Pending', 'InProgress'))
              AND NOT EXISTS (SELECT 1 FROM backup_artifacts artifact JOIN backup_run_attempts attempt
                  ON attempt."Id" = artifact."AttemptId" AND attempt."TenantId" = artifact."TenantId"
                  WHERE artifact."Id" = backup_replicas."ArtifactId" AND artifact."TenantId" = backup_replicas."TenantId" AND attempt."Status" IN (1, 2, 3, 9))
              AND NOT EXISTS (SELECT 1 FROM download_sessions hold WHERE hold."ReplicaId" = backup_replicas."Id" AND hold."TenantId" = backup_replicas."TenantId"
                  AND hold."ReleasedAt" IS NULL AND hold."ExpiresAt" > {now} AND (hold."LeaseExpiresAt" IS NULL OR hold."LeaseExpiresAt" > {now}))
            ORDER BY CASE "Status" WHEN 'DeletePending' THEN "DeleteAfter" WHEN 'DeleteFailed' THEN "DeleteNextAttemptAt" ELSE COALESCE("DeleteLeaseExpiresAt", "DeleteNextAttemptAt") END, "Id"
            LIMIT {take}
            """).ToListAsync(cancellationToken);

    private async Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimJobAsync(TenantId tenantId, Guid jobId, IReadOnlyList<DueReplica> rows, string owner,
        DateTimeOffset now, TimeSpan lease, bool dispatchExternalToAgents, Func<BackupReplica, CancellationToken, Task<bool>>? isStored,
        CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await RetentionArtifacts.LockRetentionAsync(context, tenantId, cancellationToken);
        var lockedArtifacts = new HashSet<Guid>();
        foreach (var artifactId in rows.Select(row => row.ArtifactId).Distinct().Order())
        {
            if (await RetentionArtifacts.LockArtifactAsync(context, tenantId, artifactId, skipLocked: true, cancellationToken)) lockedArtifacts.Add(artifactId);
        }
        var wanted = rows.Where(row => lockedArtifacts.Contains(row.ArtifactId)).Select(row => row.ReplicaId).ToArray();
        if (wanted.Length == 0) return [];
        var locked = await context.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM backup_replicas WHERE \"Id\" = ANY({wanted}) ORDER BY \"Id\" FOR UPDATE SKIP LOCKED").ToListAsync(cancellationToken);
        var ids = await DueAsync(context, now, locked.Count, [.. locked], dispatchExternalToAgents, cancellationToken);
        if (ids.Count == 0) return [];
        var artifacts = await context.BackupArtifacts.Include(artifact => artifact.Replicas)
            .Where(artifact => artifact.TenantId == tenantId && lockedArtifacts.Contains(artifact.Id)).ToListAsync(cancellationToken);
        var replicas = artifacts.SelectMany(artifact => artifact.Replicas).ToDictionary(replica => replica.Id);
        var guarded = ids.Where(id => replicas[id].DeleteReason is BackupDeleteReason.RetentionExpired or BackupDeleteReason.Manual && replicas[id].DeleteOperationId is null).ToArray();
        var approved = guarded.Length == 0 ? new HashSet<Guid>()
            : await RetentionDeletionGate.ApproveAsync(context, tenantId, jobId, guarded, RetentionStage.Claim, now, isStored, cancellationToken);
        var agentReplicaIds = ids.Where(id => replicas[id].OwningAgentId is not null).ToArray();
        HashSet<Guid> revokedReplicas = [];
        if (agentReplicaIds.Length != 0)
        {
            var revokedReplicaIds = await context.Database.SqlQuery<Guid>($"""
                SELECT replica."Id" AS "Value" FROM backup_replicas replica
                JOIN agents agent ON agent."Id" = replica."OwningAgentId" AND agent."TenantId" = replica."TenantId"
                WHERE replica."Id" = ANY({agentReplicaIds}) AND agent."Status" = {(int)AgentStatus.Revoked}
                """).ToListAsync(cancellationToken);
            revokedReplicas = revokedReplicaIds.ToHashSet();
        }
        var claimed = new List<ClaimedReplicaDeletion>(ids.Count);
        var changed = false;
        foreach (var replica in ids.Select(id => replicas[id]))
        {
            if (guarded.Contains(replica.Id) && !approved.Contains(replica.Id))
            {
                Withhold(context, artifacts.Single(artifact => artifact.Id == replica.ArtifactId), replica, now);
                changed = true;
                continue;
            }
            if (replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && StorageProviderTypes.External(replica.StorageProvider))
            {
                var transferLock = BackupTransferLock.Id(replica.StorageConnectionId, replica.Key);
                if (!await BackupTransferLeases.TryTakeAsync(context, transferLock, Guid.NewGuid(), TimeSpan.Zero, cancellationToken)) continue;
            }
            if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent || dispatchExternalToAgents && replica.AgentExecuted)
            {
                changed |= replica.DispatchAgentDeletion(replica.DeleteOperationId ?? Guid.NewGuid(), now,
                    now + retentionOptions.DeleteRetryDelay(Math.Max(1, replica.DeleteAttempts)));
                if (revokedReplicas.Contains(replica.Id) && replica.MarkOwnerRevoked())
                {
                    context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System,
                        AuditActions.BackupReplicaPhysicalDeleteFailed, replica.TenantId, "backup_replica", replica.Id.ToString("D"),
                        new Dictionary<string, object?> { ["artifactId"] = replica.ArtifactId.ToString("D"), ["result"] = "agent_revoked", ["failureCode"] = BackupDeleteFailureCodes.AgentRevoked, ["absenceVerified"] = false }));
                    changed = true;
                }
                continue;
            }
            if (!replica.BeginDelete(Guid.NewGuid(), owner, now, lease)) continue;
            changed = true;
            claimed.Add(new ClaimedReplicaDeletion(replica.Id, replica.TenantId, replica.ArtifactId, replica.StorageProvider, replica.StorageTarget,
                replica.Key, replica.DeleteLeaseToken!.Value, replica.DeleteAttempts));
        }
        if (!changed) return [];
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    private void Withhold(PlatformDbContext context, BackupArtifact artifact, BackupReplica replica, DateTimeOffset now)
    {
        if (artifact.Withhold(replica.Id))
        {
            context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.BackupArtifactDeleteCancelled, artifact.TenantId,
                "backup_artifact", artifact.Id.ToString("D"),
                new Dictionary<string, object?> { ["result"] = "withheld", ["reason"] = "needed_for_restore", ["replicaId"] = replica.Id.ToString("D") }));
            return;
        }
        DateTimeOffset? nextAttemptAt = replica.DeleteAttempts + 1 >= retentionOptions.DeletePermanentFailureAttempts
            ? null : now + retentionOptions.DeleteRetryDelay(Math.Max(1, replica.DeleteAttempts));
        if (!replica.WithholdDelete(BackupDeleteFailureCodes.NeededForRestore, nextAttemptAt)) return;
        context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.BackupReplicaPhysicalDeleteFailed, replica.TenantId,
            "backup_replica", replica.Id.ToString("D"),
            new Dictionary<string, object?>
            {
                ["artifactId"] = replica.ArtifactId.ToString("D"),
                ["result"] = nextAttemptAt is null ? "retries_stopped" : "retry_scheduled",
                ["absenceVerified"] = false,
                ["failureCode"] = BackupDeleteFailureCodes.NeededForRestore,
                ["attempt"] = replica.DeleteAttempts,
                ["nextAttemptAt"] = replica.DeleteNextAttemptAt
            }));
    }

    public async Task<bool> CompleteDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var replica = await context.BackupReplicas.SingleOrDefaultAsync(entity => entity.Id == replicaId, cancellationToken);
        if (replica is null || !replica.CompleteDelete(leaseToken, now)) return false;
        if (replica.StorageProvider == StorageProviderTypes.GoogleDrive)
        {
            await context.GoogleDriveFileMetadata.Where(m =>
                m.TenantId == replica.TenantId && m.ConnectionId == replica.StorageConnectionId && m.StorageKey == replica.Key)
                .ExecuteDeleteAsync(cancellationToken);
        }
        context.RecordAudit(AuditEvent.Record(
            now, UserId.System, AuditActorKind.System, AuditActions.BackupReplicaPhysicalDeleteCompleted, replica.TenantId,
            "backup_replica", replicaId.ToString("D"),
            new Dictionary<string, object?>
            {
                ["artifactId"] = replica.ArtifactId.ToString("D"),
                ["storageProvider"] = SafeStorageProvider(replica.StorageProvider),
                ["storageConnectionId"] = replica.StorageConnectionId.ToString("D"),
                ["result"] = "deleted",
                ["absenceVerified"] = true,
                ["attempt"] = replica.DeleteAttempts
            }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> FailDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, string failureCode, DateTimeOffset? nextAttemptAt, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var replica = await context.BackupReplicas.SingleOrDefaultAsync(entity => entity.Id == replicaId, cancellationToken);
        if (replica is null || !replica.FailDelete(leaseToken, now, failureCode, nextAttemptAt)) return false;
        var safeCode = failureCode is BackupDeleteFailureCodes.StorageNotConfigured or BackupDeleteFailureCodes.DeleteNotSupported or
            BackupDeleteFailureCodes.InvalidLocation or BackupDeleteFailureCodes.AccessDenied or BackupDeleteFailureCodes.StorageUnavailable or
            BackupDeleteFailureCodes.IoError or BackupDeleteFailureCodes.DeleteNotVerified or BackupDeleteFailureCodes.NetworkDenied or BackupDeleteFailureCodes.Unexpected
            ? failureCode : BackupDeleteFailureCodes.Unexpected;
        context.RecordAudit(AuditEvent.Record(
            now, UserId.System, AuditActorKind.System, AuditActions.BackupReplicaPhysicalDeleteFailed, replica.TenantId,
            "backup_replica", replicaId.ToString("D"),
            new Dictionary<string, object?>
            {
                ["artifactId"] = replica.ArtifactId.ToString("D"),
                ["result"] = nextAttemptAt is null ? "retries_stopped" : "retry_scheduled",
                ["absenceVerified"] = false,
                ["failureCode"] = safeCode,
                ["attempt"] = replica.DeleteAttempts,
                ["nextAttemptAt"] = replica.DeleteNextAttemptAt
            }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlySet<string>> FindReferencedKeysAsync(string storageProvider, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        if (keys.Count == 0) return referenced;
        await using var context = PlatformOperationsDbContext.Create(options);
        foreach (var chunk in keys.Distinct(StringComparer.Ordinal).Chunk(LookupChunk))
        {
            var found = await context.BackupReplicas.AsNoTracking()
                .Where(replica => replica.StorageProvider == storageProvider && chunk.Contains(replica.Key))
                .Select(replica => replica.Key).Distinct().ToListAsync(cancellationToken);
            referenced.UnionWith(found);
            var targets = await context.ReplicaRepairOperations.AsNoTracking()
                .Where(repair => repair.StorageProvider == storageProvider && repair.TargetKey != null && chunk.Contains(repair.TargetKey)
                    && (repair.Status == ReplicaRepairStatus.Pending || repair.Status == ReplicaRepairStatus.InProgress))
                .Select(repair => repair.TargetKey!).ToListAsync(cancellationToken);
            referenced.UnionWith(targets);
        }
        return referenced;
    }

    public async Task<IReadOnlyDictionary<Guid, BackupAttemptActivity>> GetAttemptActivityAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken)
    {
        var activity = new Dictionary<Guid, BackupAttemptActivity>();
        if (attemptIds.Count == 0) return activity;
        await using var context = PlatformOperationsDbContext.Create(options);
        foreach (var chunk in attemptIds.Distinct().Chunk(LookupChunk))
        {
            var rows = await (from attempt in context.BackupRunAttempts.AsNoTracking()
                              join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                              where chunk.Contains(attempt.Id)
                              select new
                              {
                                  AttemptId = attempt.Id, attempt.TenantId, run.JobId, attempt.RunId,
                                  AttemptStatus = attempt.Status, RunStatus = run.Status,
                                  RepairIsActive = context.ReplicaRepairOperations.Any(repair => repair.TenantId == attempt.TenantId
                                      && (repair.Status == ReplicaRepairStatus.Pending || repair.Status == ReplicaRepairStatus.InProgress)
                                      && context.BackupArtifacts.Any(artifact => artifact.TenantId == attempt.TenantId
                                          && artifact.Id == repair.ArtifactId && artifact.AttemptId == attempt.Id))
                              })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
                activity[row.AttemptId] = new BackupAttemptActivity(row.AttemptId, row.TenantId, row.JobId, row.RunId, row.AttemptStatus, row.RunStatus)
                {
                    RepairIsActive = row.RepairIsActive
                };
        }
        return activity;
    }

    public async Task<int> PruneScheduleOccurrencesAsync(DateTimeOffset decidedBefore, int limit, CancellationToken cancellationToken)
    {
        var cutoff = decidedBefore.ToUniversalTime();
        var take = Math.Clamp(limit, 1, MaxPrunePerCall);
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM backup_schedule_occurrences
            WHERE "Id" IN (
                SELECT o."Id" FROM backup_schedule_occurrences o
                WHERE o."DecidedAt" < {cutoff}
                  AND EXISTS (SELECT 1 FROM backup_schedule_occurrences newer
                              WHERE newer."TenantId" = o."TenantId" AND newer."JobId" = o."JobId" AND newer."ScheduledAt" > o."ScheduledAt")
                  AND NOT EXISTS (SELECT 1 FROM backup_runs r
                                  WHERE r."Id" = o."RunId" AND r."TenantId" = o."TenantId" AND r."Status" NOT IN (4, 5, 6, 7))
                ORDER BY o."DecidedAt", o."Id"
                LIMIT {take})
            """, cancellationToken);
    }

    private static string SafeStorageProvider(string provider) => provider is StorageProviderTypes.Local or StorageProviderTypes.Central || StorageProviderTypes.External(provider) ? provider : "other";

    public async Task<ClaimedStorageCleanup?> BeginSweptDeletionAsync(
        string storageProvider, string storageName, TenantId? storageScope, ManagedStorageKey key, string objectKey,
        DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageName);
        if (!ManagedBackupLayout.TryParseStorageKey(objectKey, out var parsed) || parsed != key) return null;
        if (storageScope is { } scope && scope.Value != key.TenantId) return null;
        now = now.ToUniversalTime();
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{storageProvider}\n{storageName}\n{objectKey}"));
        var targetIdentity = Convert.ToHexStringLower(digest);
        var tenantId = new TenantId(key.TenantId);

        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = BitConverter.ToInt64(digest);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken);

        var existing = await context.BackupStorageCleanups
            .SingleOrDefaultAsync(c => c.StorageProvider == storageProvider && c.StorageName == storageName && c.TargetIdentity == targetIdentity, cancellationToken);
        if (existing is not null)
        {
            if (existing.Status == BackupStorageCleanupStatus.Completed) return null;
            if (existing.Claim(Guid.NewGuid(), now, leaseDuration))
            {
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new ClaimedStorageCleanup(
                    existing.Id, existing.TenantId, existing.JobId, existing.RunId, existing.AttemptId,
                    existing.StorageProvider, existing.StorageName, existing.TargetIdentity, existing.Key, existing.IsPartial, existing.LeaseToken!.Value);
            }
            return null;
        }

        var activity = await (from attempt in context.BackupRunAttempts
                              join run in context.BackupRuns on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                              where attempt.Id == key.AttemptId && attempt.TenantId == tenantId &&
                                  run.Id == key.RunId && run.JobId == key.JobId
                              select attempt.Id).SingleOrDefaultAsync(cancellationToken);
        if (activity == Guid.Empty) return null;

        var cleanup = new BackupStorageCleanup(
            Guid.NewGuid(), tenantId, key.JobId, key.RunId, key.AttemptId, storageProvider, storageName, targetIdentity,
            objectKey, key.IsPartial, now, Guid.NewGuid(), now + leaseDuration);
        context.BackupStorageCleanups.Add(cleanup);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ClaimedStorageCleanup(
            cleanup.Id, cleanup.TenantId, cleanup.JobId, cleanup.RunId, cleanup.AttemptId,
            cleanup.StorageProvider, cleanup.StorageName, cleanup.TargetIdentity, cleanup.Key, cleanup.IsPartial, cleanup.LeaseToken!.Value);
    }

    public async Task<IReadOnlyList<PendingStorageCleanup>> ListPendingSweptDeletionsAsync(
        string storageProvider, string storageName, TenantId? storageScope, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageName);
        now = now.ToUniversalTime();
        var take = Math.Clamp(limit, 1, MaxClaimBatch);
        await using var context = PlatformOperationsDbContext.Create(options);
        var query = context.BackupStorageCleanups.AsNoTracking()
            .Where(c => c.StorageProvider == storageProvider && c.StorageName == storageName && c.Status == BackupStorageCleanupStatus.Pending
                && (c.LeaseExpiresAt == null || c.LeaseExpiresAt <= now));
        if (storageScope is { } scope)
        {
            query = query.Where(c => c.TenantId == scope);
        }
        var list = await query.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Take(take)
            .Select(c => new PendingStorageCleanup(
                c.Id, c.TenantId, c.JobId, c.RunId, c.AttemptId, c.StorageProvider, c.StorageName, c.TargetIdentity, c.Key, c.IsPartial))
            .ToListAsync(cancellationToken);
        return list;
    }

    public async Task<ClaimedStorageCleanup?> ClaimPendingSweptDeletionAsync(
        Guid cleanupId, TenantId? storageScope, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var cleanup = await context.BackupStorageCleanups
            .SingleOrDefaultAsync(c => c.Id == cleanupId && (storageScope == null || c.TenantId == storageScope), cancellationToken);
        if (cleanup is null || !cleanup.Claim(Guid.NewGuid(), now, leaseDuration)) return null;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ClaimedStorageCleanup(
            cleanup.Id, cleanup.TenantId, cleanup.JobId, cleanup.RunId, cleanup.AttemptId,
            cleanup.StorageProvider, cleanup.StorageName, cleanup.TargetIdentity, cleanup.Key, cleanup.IsPartial, cleanup.LeaseToken!.Value);
    }

    public async Task<bool> CompleteSweptDeletionAsync(Guid cleanupId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var cleanup = await context.BackupStorageCleanups.SingleOrDefaultAsync(c => c.Id == cleanupId, cancellationToken);
        if (cleanup is null || !cleanup.Complete(leaseToken, now)) return false;

        var auditExists = await context.AuditEvents.AnyAsync(audit => audit.Action == AuditActions.BackupStorageOrphanDeleteCompleted &&
            audit.TargetId == cleanup.TargetIdentity && audit.TenantId == cleanup.TenantId, cancellationToken);
        if (!auditExists)
        {
            context.RecordAudit(AuditEvent.Record(
                now, UserId.System, AuditActorKind.System, AuditActions.BackupStorageOrphanDeleteCompleted, cleanup.TenantId,
                "backup_storage_object", cleanup.TargetIdentity,
                new Dictionary<string, object?>
                {
                    ["attemptId"] = cleanup.AttemptId.ToString("D"),
                    ["runId"] = cleanup.RunId.ToString("D"),
                    ["jobId"] = cleanup.JobId.ToString("D"),
                    ["storageProvider"] = SafeStorageProvider(cleanup.StorageProvider),
                    ["result"] = "deleted",
                    ["absenceVerified"] = true,
                    ["kind"] = cleanup.IsPartial ? "partial_upload" : "orphan"
                }));
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
