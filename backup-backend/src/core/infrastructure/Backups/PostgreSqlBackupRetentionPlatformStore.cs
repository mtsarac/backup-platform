using BackupPlatform.Agents.Connectivity;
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
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlBackupRetentionPlatformStore(DbContextOptions<PlatformDbContext> options, IStoredObjectProbe probe,
    BackupRetentionOptions? retention = null, IRetentionClock? clock = null, AgentConnectivityOptions? connectivity = null,
    ILogger<PostgreSqlBackupRetentionPlatformStore>? logger = null) : IBackupRetentionPlatformStore
{
    public async Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await RetentionArtifacts.GetAsync(context, tenantId, artifactId, cancellationToken);
    }

    private readonly BackupRetentionOptions retentionOptions = retention ?? new BackupRetentionOptions();

    private readonly IRetentionClock time = clock ?? new DatabaseRetentionClock(options);

    private RetentionDecision Decision() => new(probe, retentionOptions.DeletionProbeBudget, (connectivity ?? new AgentConnectivityOptions()).OfflineTimeout);

    private const int MaxScanBatch = 1000;

    private const int MaxClaimBatch = 500;

    private const int LookupChunk = 500;

    private const int MaxPrunePerCall = 10_000;

    private sealed record JobRow(Guid Id, Guid TenantId);

    public async Task<BackupRetentionApplication> ApplyExpiredRetentionAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken, Guid? afterJobId = null)
    {
        now = (await time.NowAsync(now, cancellationToken)).ToUniversalTime();
        var take = Math.Clamp(limit, 1, MaxScanBatch);
        var after = afterJobId ?? Guid.Empty;
        List<JobRow> jobs;
        await using (var scan = PlatformOperationsDbContext.Create(options))
        {
            jobs = await scan.Database.SqlQuery<JobRow>($"""
                SELECT job."Id", job."TenantId" FROM backup_jobs job
                WHERE job."Id" > {after} AND EXISTS (
                    SELECT 1 FROM backup_runs run
                    JOIN backup_run_attempts attempt ON attempt."RunId" = run."Id" AND attempt."TenantId" = run."TenantId"
                    JOIN backup_artifacts artifact ON artifact."AttemptId" = attempt."Id" AND artifact."TenantId" = attempt."TenantId"
                    JOIN backup_replicas replica ON replica."ArtifactId" = artifact."Id" AND replica."TenantId" = artifact."TenantId"
                    WHERE run."JobId" = job."Id" AND run."TenantId" = job."TenantId" AND artifact."RetentionPinnedAt" IS NULL
                        AND replica."Status" = 'Available' AND replica."VerificationState" = 'Verified')
                ORDER BY job."Id"
                LIMIT {take}
                """).ToListAsync(cancellationToken);
        }

        int examined = 0, moved = 0;
        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (artifacts, replicas) = await MarkJobAsync(new TenantId(job.TenantId), job.Id, now, cancellationToken);
                examined += artifacts;
                moved += replicas;
            }
            catch (DbUpdateConcurrencyException)
            {
            }
            catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception))
            {
            }
        }

        return new BackupRetentionApplication(examined, moved, jobs.Count < take ? null : jobs[^1].Id);
    }

    private sealed record MarkedPiece(int Examined, int Moved, bool HasMore);

    private async Task<(int Examined, int Moved)> MarkJobAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int examined = 0, moved = 0;
        MarkedPiece piece;
        do
        {
            piece = await MarkPieceAsync(tenantId, jobId, now, cancellationToken);
            examined += piece.Examined;
            moved += piece.Moved;
        }
        while (piece.HasMore);
        return (examined, moved);
    }

    private async Task<MarkedPiece> MarkPieceAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var decision = Decision();
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await RetentionArtifacts.LockRetentionAsync(context, tenantId, cancellationToken);
        var candidates = await (from artifact in context.BackupArtifacts.AsNoTracking()
                                join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                                join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                                from replica in artifact.Replicas
                                where artifact.TenantId == tenantId && run.JobId == jobId && artifact.RetentionPinnedAt == null
                                    && replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified"
                                    && attempt.Status != BackupStatus.Pending && attempt.Status != BackupStatus.Leased
                                    && attempt.Status != BackupStatus.Running && attempt.Status != BackupStatus.Paused
                                select new
                                {
                                    ArtifactId = artifact.Id, ReplicaId = replica.Id, artifact.FirstLsn, artifact.LastLsn, artifact.BackupType,
                                    FinishedAt = (artifact.IsCopyOnly == true || artifact.DatabaseFamilyId == null ? null : artifact.BackupFinishedAt)
                                        ?? artifact.AcceptedAt ?? artifact.CreatedAt
                                }).ToListAsync(cancellationToken);
        var requested = candidates.Select(candidate => candidate.ReplicaId).ToArray();
        var approved = await decision.ApproveAsync(context, tenantId, jobId, requested, byUser: false, now, cancellationToken);
        if (approved.Count == 0) return new(0, 0, false);

        var dependentsFirst = candidates.Where(candidate => approved.Contains(candidate.ReplicaId))
            .OrderByDescending(candidate => candidate.FinishedAt).ThenByDescending(candidate => candidate.LastLsn)
            .ThenByDescending(candidate => candidate.FirstLsn).ThenByDescending(candidate => DependencyDepth(candidate.BackupType))
            .ThenByDescending(candidate => candidate.ArtifactId)
            .Select(candidate => candidate.ArtifactId).Distinct().ToList();
        var piece = dependentsFirst.Take(retentionOptions.DeletionMarkPieceSize).ToList();
        var free = await RetentionArtifacts.LockFreeArtifactsAsync(context, tenantId, [.. piece], cancellationToken);
        var locked = piece.TakeWhile(free.Contains).ToList();
        if (locked.Count < piece.Count)
        {
            logger?.LogWarning("Retention marking of job {JobId} stopped at locked backup {ArtifactId}; it and the older ones are marked in a later run.",
                jobId, piece[locked.Count]);
        }
        if (locked.Count == 0) return new(0, 0, false);
        decision.Freeze();
        approved = await decision.ApproveAsync(context, tenantId, jobId, requested, byUser: false, now, cancellationToken);
        var moved = 0;
        foreach (var artifact in await context.BackupArtifacts.Include(entity => entity.Replicas)
            .Where(entity => entity.TenantId == tenantId && locked.Contains(entity.Id)).ToListAsync(cancellationToken))
        {
            var applied = artifact.ApplyRetention(now, approved);
            if (applied == 0) continue;
            context.RecordAudit(AuditEvent.Record(
                now, UserId.System, AuditActorKind.System, AuditActions.BackupArtifactRetentionApplied, artifact.TenantId,
                "backup_artifact", artifact.Id.ToString("D"),
                new Dictionary<string, object?> { ["result"] = "delete_pending", ["reason"] = "RetentionExpired", ["replicasMoved"] = applied }));
            moved += applied;
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(locked.Count, moved, moved > 0 && locked.Count == piece.Count && dependentsFirst.Count > piece.Count);
    }

    private static int DependencyDepth(string backupType) => backupType switch
    {
        BackupTypes.TransactionLog => 2,
        BackupTypes.Differential => 1,
        _ => 0
    };

    private sealed record DueReplica(Guid ReplicaId, Guid TenantId, Guid ArtifactId, Guid JobId, DateTimeOffset DueAt);

    public async Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimDueDeletionsAsync(string owner, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        now = (await time.NowAsync(now, cancellationToken)).ToUniversalTime();
        var take = Math.Clamp(limit, 1, MaxClaimBatch);
        var claimed = new List<ClaimedReplicaDeletion>(take);
        DueReplica? after = null;
        while (claimed.Count < take)
        {
            List<DueReplica> page;
            await using (var scan = PlatformOperationsDbContext.Create(options))
            {
                page = await DueAsync(scan, now, take, null, after, cancellationToken);
            }
            foreach (var group in page.GroupBy(row => (row.TenantId, row.JobId)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (claimed.Count >= take) break;
                claimed.AddRange(await ClaimJobAsync(new TenantId(group.Key.TenantId), group.Key.JobId, [.. group.Take(take - claimed.Count)], owner, now, lease,
                    cancellationToken));
            }
            if (page.Count < take) break;
            after = page[^1];
        }
        return claimed;
    }

    private static Task<List<DueReplica>> DueAsync(PlatformDbContext context, DateTimeOffset now, int take, Guid[]? among, DueReplica? after,
        CancellationToken cancellationToken)
    {
        var afterAt = after?.DueAt ?? DateTimeOffset.MinValue;
        var afterId = after?.ReplicaId ?? Guid.Empty;
        return context.Database.SqlQuery<DueReplica>($"""
            SELECT * FROM (
                SELECT backup_replicas."Id" AS "ReplicaId", backup_replicas."TenantId", backup_replicas."ArtifactId", run."JobId",
                    CASE backup_replicas."Status" WHEN 'DeletePending' THEN "DeleteAfter" WHEN 'DeleteFailed' THEN "DeleteNextAttemptAt"
                        ELSE COALESCE("DeleteLeaseExpiresAt", "DeleteNextAttemptAt") END AS "DueAt"
                FROM backup_replicas
                JOIN backup_artifacts artifact ON artifact."Id" = backup_replicas."ArtifactId" AND artifact."TenantId" = backup_replicas."TenantId"
                JOIN backup_run_attempts attempt ON attempt."Id" = artifact."AttemptId" AND attempt."TenantId" = artifact."TenantId"
                JOIN backup_runs run ON run."Id" = attempt."RunId" AND run."TenantId" = attempt."TenantId"
                WHERE (CAST({among} AS uuid[]) IS NULL OR backup_replicas."Id" = ANY({among}))
                  AND ((backup_replicas."Status" = 'DeletePending' AND "DeleteAfter" <= {now})
                   OR (backup_replicas."Status" = 'DeleteFailed' AND "DeleteNextAttemptAt" <= {now})
                   OR (backup_replicas."Status" = 'Deleting' AND ("DeleteLeaseExpiresAt" <= {now}
                       OR ("DeleteLeaseToken" IS NULL AND "DeleteNextAttemptAt" <= {now}
                           AND ("ExecutionLocation" = 'Agent' OR "StorageProvider" IN ('sftp', 'google-drive'))))))
                  AND attempt."Status" NOT IN (1, 2, 3, 9)
                  AND NOT EXISTS (SELECT 1 FROM restore_replica_pins pin WHERE pin."ReplicaId" = backup_replicas."Id" AND pin."ReleasedAt" IS NULL)
                  AND NOT EXISTS (SELECT 1 FROM replica_repair_operations repair WHERE repair."SourceReplicaId" = backup_replicas."Id" AND repair."TenantId" = backup_replicas."TenantId" AND repair."Status" IN ('Pending', 'InProgress'))
                  AND NOT EXISTS (SELECT 1 FROM download_sessions hold WHERE hold."ReplicaId" = backup_replicas."Id" AND hold."TenantId" = backup_replicas."TenantId"
                      AND hold."ReleasedAt" IS NULL AND hold."ExpiresAt" > {now} AND (hold."LeaseExpiresAt" IS NULL OR hold."LeaseExpiresAt" > {now}))
            ) due
            WHERE ("DueAt", "ReplicaId") > ({afterAt}, {afterId})
            ORDER BY "DueAt", "ReplicaId"
            LIMIT {take}
            """).ToListAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimJobAsync(TenantId tenantId, Guid jobId, IReadOnlyList<DueReplica> rows, string owner,
        DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken)
    {
        using var decision = Decision();
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await RetentionArtifacts.LockRetentionAsync(context, tenantId, cancellationToken);
        var due = rows.Select(row => row.ReplicaId).ToArray();
        var probed = await context.BackupReplicas.AsNoTracking().Where(replica => replica.TenantId == tenantId && due.Contains(replica.Id))
            .ToListAsync(cancellationToken);
        foreach (var byUser in new[] { false, true })
        {
            var guarded = Guarded(probed, byUser);
            if (guarded.Length != 0) await decision.ApproveAsync(context, tenantId, jobId, guarded, byUser, now, cancellationToken);
        }
        decision.Freeze();

        var lockedArtifacts = new HashSet<Guid>();
        foreach (var artifactId in rows.Select(row => row.ArtifactId).Distinct().Order())
        {
            if (await RetentionArtifacts.LockArtifactAsync(context, tenantId, artifactId, skipLocked: true, cancellationToken)) lockedArtifacts.Add(artifactId);
        }
        var wanted = rows.Where(row => lockedArtifacts.Contains(row.ArtifactId)).Select(row => row.ReplicaId).ToArray();
        if (wanted.Length == 0) return [];
        var locked = await context.Database.SqlQuery<Guid>(
            $"SELECT \"Id\" AS \"Value\" FROM backup_replicas WHERE \"Id\" = ANY({wanted}) ORDER BY \"Id\" FOR UPDATE SKIP LOCKED").ToListAsync(cancellationToken);
        var ids = (await DueAsync(context, now, wanted.Length, [.. locked], null, cancellationToken))
            .Select(row => row.ReplicaId).ToList();
        if (ids.Count == 0) return [];
        var artifacts = await context.BackupArtifacts.Include(artifact => artifact.Replicas)
            .Where(artifact => artifact.TenantId == tenantId && lockedArtifacts.Contains(artifact.Id)).ToListAsync(cancellationToken);
        var replicas = artifacts.SelectMany(artifact => artifact.Replicas).ToDictionary(replica => replica.Id);
        var held = new HashSet<Guid>();
        foreach (var byUser in new[] { false, true })
        {
            var guarded = Guarded(ids.Select(id => replicas[id]), byUser);
            if (guarded.Length == 0) continue;
            var approved = await decision.ApproveAsync(context, tenantId, jobId, guarded, byUser, now, cancellationToken);
            held.UnionWith(guarded.Where(id => !approved.Contains(id)));
        }
        var grantedAt = (await time.NowAsync(now, cancellationToken)).ToUniversalTime();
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
            if (held.Contains(replica.Id))
            {
                decision.Withhold(context, artifacts.Single(artifact => artifact.Id == replica.ArtifactId), replica, now, retentionOptions);
                changed = true;
                continue;
            }
            if (replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && StorageProviderTypes.External(replica.StorageProvider))
            {
                var transferLock = BackupTransferLock.Id(replica.StorageConnectionId, replica.Key);
                if (!await BackupTransferLeases.TryTakeAsync(context, transferLock, Guid.NewGuid(), TimeSpan.Zero, cancellationToken)) continue;
            }
            if (replica.AgentExecuted)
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
            if (!replica.BeginDelete(Guid.NewGuid(), owner, grantedAt, lease)) continue;
            changed = true;
            claimed.Add(new ClaimedReplicaDeletion(replica.Id, replica.TenantId, replica.ArtifactId, replica.StorageProvider, replica.StorageTarget,
                replica.Key, replica.DeleteLeaseToken!.Value, replica.DeleteAttempts));
        }
        if (!changed) return [];
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    private static Guid[] Guarded(IEnumerable<BackupReplica> due, bool byUser) =>
        [.. due.Where(replica => replica.DeleteOperationId is null
            && replica.DeleteReason == (byUser ? BackupDeleteReason.Manual : BackupDeleteReason.RetentionExpired)).Select(replica => replica.Id)];

    private sealed record LeaseSample(DateTimeOffset ExpiresAt, DateTimeOffset DatabaseNow);

    public async Task<TimeSpan?> RemainingDeletionLeaseAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var lease = await context.Database.SqlQuery<LeaseSample>($"""
            SELECT "DeleteLeaseExpiresAt" AS "ExpiresAt", clock_timestamp() AS "DatabaseNow" FROM backup_replicas
            WHERE "Id" = {replicaId} AND "Status" = 'Deleting' AND "DeleteLeaseToken" = {leaseToken}
            """).SingleOrDefaultAsync(cancellationToken);
        if (lease is null) return null;
        var current = time.Resolve(lease.DatabaseNow, now).ToUniversalTime();
        return lease.ExpiresAt > current ? lease.ExpiresAt - current : null;
    }

    public async Task<bool> CompleteDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var replica = await context.BackupReplicas.SingleOrDefaultAsync(entity => entity.Id == replicaId, cancellationToken);
        if (replica is null || !replica.CompleteDelete(leaseToken, now)) return false;
        var chainId = await context.BackupArtifacts.AsNoTracking()
            .Where(item => item.TenantId == replica.TenantId && item.Id == replica.ArtifactId)
            .Select(item => (Guid?)item.ChainId).SingleOrDefaultAsync(cancellationToken);
        if (chainId is { } id)
        {
            var chain = await context.BackupChains.SingleOrDefaultAsync(item => item.TenantId == replica.TenantId && item.Id == id
                && item.AdmissionState == BackupChainAdmissionState.Active, cancellationToken);
            var others = await context.BackupReplicas.AsNoTracking().Where(item => item.TenantId == replica.TenantId
                && item.ArtifactId == replica.ArtifactId && item.Id != replicaId).ToListAsync(cancellationToken);
            if (chain is not null && !others.Any(item => item.IsRestorable(now)))
                chain.ObserveRequiredMemberUnavailable(now);
        }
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
