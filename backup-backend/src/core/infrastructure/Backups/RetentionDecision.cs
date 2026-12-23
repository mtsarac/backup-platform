using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class RetentionDecision(IStoredObjectProbe stored, TimeSpan budget, TimeSpan agentOfflineAfter, AgentId? pollingAgent = null) : IDisposable
{
    private static readonly TimeSpan ReturnDelayAfterLease = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan NeededCopyCheckInterval = TimeSpan.FromHours(1);

    private readonly Dictionary<Guid, bool> _confirmed = [];
    private CancellationTokenSource? _deadline;
    private bool _frozen;

    public void Freeze() => _frozen = true;

    public void Dispose() => _deadline?.Dispose();

    private sealed record JobBackups(BackupJob Job, IReadOnlyDictionary<Guid, BackupReplica> Replicas, IReadOnlyList<RetentionBackup> Backups, bool AgentOnline);

    private async Task<JobBackups?> LoadAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await context.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup_jobs WHERE \"Id\" = {jobId} AND \"TenantId\" = {tenantId.Value} FOR SHARE")
            .ToListAsync(cancellationToken);
        var job = await context.BackupJobs.AsNoTracking().SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == jobId, cancellationToken);
        if (job is null) return null;
        var agentId = job.AgentId;
        var agentActive = await context.Agents.AsNoTracking()
            .AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken);
        var revoked = !agentActive && await context.Agents.AsNoTracking()
            .AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Revoked, cancellationToken);
        var seenSince = now - agentOfflineAfter;
        var agentOnline = agentActive && (agentId.Equals(pollingAgent) || await context.AgentConnectivity.AsNoTracking()
            .AnyAsync(record => record.TenantId == tenantId && record.AgentId == agentId && record.LastSeenAt >= seenSince, cancellationToken));
        var rows = await (from artifact in context.BackupArtifacts.AsNoTracking()
                          join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                          join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                          where artifact.TenantId == tenantId && run.JobId == jobId
                              && artifact.Replicas.Any(replica => replica.Status != BackupReplicaStatus.Deleted)
                          select new { Artifact = artifact, Replicas = artifact.Replicas.ToList(), attempt.Status, run.Configuration })
            .ToListAsync(cancellationToken);

        var replicas = rows.SelectMany(row => row.Replicas).ToDictionary(replica => replica.Id);
        var local = job.Configuration.Destinations.Where(destination => destination.StorageExecutionLocation == BackupStorageExecutionLocation.Agent)
            .Select(destination => (destination.StorageProvider, Target: destination.StorageTarget ?? destination.StorageProvider)).ToHashSet();

        RetentionCopy Copy(BackupArtifact artifact, BackupReplica replica)
        {
            var going = replica.Status is BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed
                || replica.Status == BackupReplicaStatus.DeletePending && replica.DeleteReason != BackupDeleteReason.RetentionExpired;
            var destination = replica.ExecutionLocation == BackupStorageExecutionLocation.Agent
                ? $"{replica.OwningAgentId}/{replica.StorageProvider}/{replica.StorageTarget}"
                : null;
            return new(replica.Id, !going && !(revoked && destination is not null) && BackupRetrievability.CanStillBeRetrieved(artifact, replica, agentId), going, destination,
                destination is null || replica.OwningAgentId == agentId.Value && local.Contains((replica.StorageProvider, replica.StorageTarget)));
        }

        var backups = rows.Select(row =>
        {
            var family = row.Artifact.IsCopyOnly == true ? null : row.Artifact.DatabaseFamilyId;
            var finished = (family is null ? null : row.Artifact.BackupFinishedAt) ?? row.Artifact.AcceptedAt ?? row.Artifact.CreatedAt;
            var proven = family is not null && row.Artifact.LastValidRestoreTime is { } valid && valid < finished ? valid : finished;
            return new RetentionBackup(row.Artifact.Id, row.Configuration.Database, family, row.Artifact.BackupType, finished, proven,
                row.Status == BackupStatus.Succeeded,
                [.. row.Replicas.Where(replica => replica.VerificationState == "Verified" && replica.Status is not (BackupReplicaStatus.Deleted or BackupReplicaStatus.Quarantined))
                    .Select(replica => Copy(row.Artifact, replica))],
                row.Artifact.RecoveryForkId ?? Guid.Empty, row.Artifact.FirstLsn ?? 0, row.Artifact.LastLsn ?? 0, row.Artifact.DifferentialBaseLsn);
        }).ToList();
        return new(job, replicas, backups, agentOnline);
    }

    public async Task<BackupDeletionCheck> CheckRemainingAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, Guid artifactId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await LoadAsync(context, tenantId, jobId, now, cancellationToken) is not { } loaded
            || !loaded.Backups.Any(backup => backup.ArtifactId == artifactId && IsRestorable(backup))) return new(BackupDeleteWarning.None);
        string? unconfirmed = null;
        foreach (var other in loaded.Backups.Where(backup => backup.ArtifactId != artifactId && IsRestorable(backup)).OrderByDescending(backup => backup.FinishedAt))
        {
            foreach (var copy in other.Copies.Where(copy => copy.Evidence))
            {
                var replica = loaded.Replicas[copy.ReplicaId];
                if (await ConfirmAsync(replica, loaded.AgentOnline, cancellationToken)) return new(BackupDeleteWarning.None);
                unconfirmed ??= replica.ExecutionLocation == BackupStorageExecutionLocation.Agent
                    ? BackupDeletionCheck.AgentOffline : BackupDeletionCheck.StorageUnreachable;
            }
        }
        return unconfirmed is null ? new(BackupDeleteWarning.LastBackup) : new(BackupDeleteWarning.OthersUnconfirmed, unconfirmed);

        static bool IsRestorable(RetentionBackup backup) => backup.Successful && backup.Copies.Any(copy => copy.Evidence);
    }

    public async Task<IReadOnlySet<Guid>> ApproveAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, IReadOnlyCollection<Guid> replicaIds,
        bool byUser, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var none = new HashSet<Guid>();
        if (await LoadAsync(context, tenantId, jobId, now, cancellationToken) is not { } loaded) return none;
        var (job, replicas, backups, agentOnline) = loaded;
        var evidence = backups.Where(backup => backup.Copies.Any(copy => copy.Evidence)).Select(backup => backup.ArtifactId).ToHashSet();
        var members = (await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, now, cancellationToken, existingOnly: true))
            .Select(member => member with { IsRestorable = evidence.Contains(member.ArtifactId) }).ToList();
        var requested = replicaIds.Where(replicas.ContainsKey).Select(id => replicas[id]).ToList();
        foreach (var replica in requested.Where(IsAttemptedBackendDelete))
            await ConfirmAsync(replica, agentOnline, cancellationToken);
        var cut = new RetentionCut(backups, members, job.Configuration.Database,
            copy => ConfirmAsync(replicas[copy.ReplicaId], agentOnline, cancellationToken));

        var approved = requested.Where(replica => !replica.WasVerified).Select(replica => replica.Id).ToHashSet();
        var guarded = requested.Where(replica => replica.WasVerified).ToList();
        if (guarded.Count == 0) return approved;

        if (byUser)
        {
            foreach (var artifact in guarded.GroupBy(replica => replica.ArtifactId))
            {
                if (!await cut.IsNeededByLaterBackupAsync(artifact.Key)) approved.UnionWith(artifact.Select(replica => replica.Id));
            }
        }
        else if (job.RetentionPolicy.Enabled)
        {
            var expired = await cut.ExpiredAsync(now - job.RetentionPolicy.KeepFor);
            approved.UnionWith(guarded.Where(replica => expired.Contains(replica.Id)).Select(replica => replica.Id));
        }

        return approved;
    }

    private static bool IsAttemptedBackendDelete(BackupReplica replica) =>
        replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && replica.Status is BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed;

    private async Task<bool> ConfirmAsync(BackupReplica replica, bool agentOnline, CancellationToken cancellationToken)
    {
        if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent) return agentOnline;
        if (_confirmed.TryGetValue(replica.Id, out var known)) return known;
        if (_frozen) return false;
        if (_deadline is null)
        {
            _deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _deadline.CancelAfter(budget);
        }

        var found = false;
        try
        {
            found = !_deadline.IsCancellationRequested
                && await stored.IsStoredAsync(replica, _deadline.Token).WaitAsync(_deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            found = false;
        }

        return _confirmed[replica.Id] = found;
    }

    internal void Withhold(PlatformDbContext context, BackupArtifact artifact, BackupReplica replica, DateTimeOffset now, BackupRetentionOptions options)
    {
        if (artifact.Withhold(replica.Id))
        {
            context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.BackupArtifactDeleteCancelled, artifact.TenantId,
                "backup_artifact", artifact.Id.ToString("D"),
                new Dictionary<string, object?> { ["result"] = "withheld", ["reason"] = BackupDeleteFailureCodes.NeededForRestore, ["replicaId"] = replica.Id.ToString("D") }));
            return;
        }
        var alreadyHeld = replica.DeleteFailureCode == BackupDeleteFailureCodes.NeededForRestore;
        var returnAt = (alreadyHeld ? replica.DeleteNextAttemptAt
            : (replica.DeleteLeaseExpiresAt ?? replica.LastDeleteAttemptAt + options.DeleteLeaseDuration) + ReturnDelayAfterLease) ?? now;
        if (returnAt <= now && _confirmed.GetValueOrDefault(replica.Id) && artifact.ReturnWithheld(replica.Id))
        {
            context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.BackupArtifactDeleteCancelled, artifact.TenantId,
                "backup_artifact", artifact.Id.ToString("D"),
                new Dictionary<string, object?> { ["result"] = "returned", ["reason"] = BackupDeleteFailureCodes.NeededForRestore, ["replicaId"] = replica.Id.ToString("D") }));
            return;
        }
        if (!replica.WithholdDelete(BackupDeleteFailureCodes.NeededForRestore, returnAt > now ? returnAt : now + NeededCopyCheckInterval) || alreadyHeld) return;
        context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, AuditActions.BackupReplicaPhysicalDeleteFailed, replica.TenantId,
            "backup_replica", replica.Id.ToString("D"),
            new Dictionary<string, object?>
            {
                ["artifactId"] = replica.ArtifactId.ToString("D"),
                ["result"] = "retry_scheduled",
                ["absenceVerified"] = false,
                ["failureCode"] = BackupDeleteFailureCodes.NeededForRestore,
                ["attempt"] = replica.DeleteAttempts,
                ["nextAttemptAt"] = replica.DeleteNextAttemptAt
            }));
    }
}
