using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class RetentionDecision(IStoredObjectProbe stored, TimeSpan budget, TimeSpan agentOfflineAfter, AgentId? pollingAgent = null) : IDisposable
{
    private static readonly TimeSpan ReturnDelayAfterLease = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan NeededCopyCheckInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan RemainingCopyProbeLimit = TimeSpan.FromSeconds(3);

    private readonly Dictionary<Guid, bool> _confirmed = [];
    private CancellationTokenSource? _deadline;
    private bool _frozen;

    public void Freeze() => _frozen = true;

    public void Dispose() => _deadline?.Dispose();

    public async Task<IReadOnlySet<Guid>> ApproveAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, IReadOnlyCollection<Guid> replicaIds,
        bool byUser, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var none = new HashSet<Guid>();
        await context.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup_jobs WHERE \"Id\" = {jobId} AND \"TenantId\" = {tenantId.Value} FOR SHARE")
            .ToListAsync(cancellationToken);
        var job = await context.BackupJobs.AsNoTracking().SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == jobId, cancellationToken);
        if (job is null) return none;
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
                          select new { Artifact = artifact, Replicas = artifact.Replicas.ToList(), attempt.Status, run.Configuration, Complete = run.SkippedFiles == null })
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
            return new(replica.Id, !going && BackupRetrievability.CanStillBeRetrieved(artifact, replica, agentId, revoked, now), going, destination,
                destination is null || replica.OwningAgentId == agentId.Value && local.Contains((replica.StorageProvider, replica.StorageTarget)));
        }

        var backups = rows.Select(row =>
        {
            var family = row.Artifact.IsCopyOnly == true ? null : row.Artifact.DatabaseFamilyId;
            var finished = row.Artifact.FinishedAt;
            var proven = family is not null && row.Artifact.LastValidRestoreTime is { } valid && valid < finished ? valid : finished;
            return new RetentionBackup(row.Artifact.Id, row.Configuration.Database, family, row.Artifact.BackupType, finished, proven,
                row.Status == BackupStatus.Succeeded,
                [.. row.Replicas.Where(replica => replica.VerificationState == "Verified" && replica.Status is not (BackupReplicaStatus.Deleted or BackupReplicaStatus.Quarantined))
                    .Select(replica => Copy(row.Artifact, replica))],
                row.Artifact.RecoveryForkId ?? Guid.Empty, row.Artifact.FirstLsn ?? 0, row.Artifact.LastLsn ?? 0, row.Artifact.DifferentialBaseLsn, row.Artifact.RetentionPinnedAt is not null,
                row.Complete);
        }).ToList();
        var evidence = backups.Where(backup => backup.Copies.Any(copy => copy.Evidence)).Select(backup => backup.ArtifactId).ToHashSet();
        var members = (await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, now, cancellationToken))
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

    private sealed class RecordedCopies : IStoredObjectProbe
    {
        public Task<bool> IsStoredAsync(BackupReplica replica, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    public static async Task<IReadOnlySet<Guid>> KeptByRecordedCopiesAsync(PlatformDbContext context, TenantId tenantId, Guid jobId,
        IReadOnlyCollection<Guid> artifactIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var copies = await context.BackupReplicas.AsNoTracking()
            .Where(replica => replica.TenantId == tenantId && artifactIds.Contains(replica.ArtifactId)
                && replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified")
            .Select(replica => new { replica.Id, replica.ArtifactId }).ToListAsync(cancellationToken);
        using var decision = new RetentionDecision(new RecordedCopies(), new BackupRetentionOptions().DeletionProbeBudget,
            new AgentConnectivityOptions().OfflineTimeout);
        var approved = await decision.ApproveAsync(context, tenantId, jobId, copies.Select(copy => copy.Id).ToArray(), byUser: false, now, cancellationToken);
        return copies.Where(copy => !approved.Contains(copy.Id)).Select(copy => copy.ArtifactId).ToHashSet();
    }

    private static bool IsAttemptedBackendDelete(BackupReplica replica) =>
        replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && replica.Status is BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed;

    private async Task<bool> ConfirmAsync(BackupReplica replica, bool agentOnline, CancellationToken cancellationToken)
    {
        if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent) return agentOnline;
        if (_confirmed.TryGetValue(replica.Id, out var known)) return known;
        if (_frozen) return false;
        var deadline = Deadline(cancellationToken);

        var found = false;
        try
        {
            found = !deadline.IsCancellationRequested
                && await stored.IsStoredAsync(replica, deadline).WaitAsync(deadline);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            found = false;
        }

        return _confirmed[replica.Id] = found;
    }

    private CancellationToken Deadline(CancellationToken cancellationToken)
    {
        if (_deadline is null)
        {
            _deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _deadline.CancelAfter(budget);
        }
        return _deadline.Token;
    }

    public async Task<BackupDeletionCheck> CheckRemainingAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, Guid artifactId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var job = await context.BackupJobs.AsNoTracking().SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == jobId, cancellationToken);
        if (job is null) return new(BackupDeleteWarning.None);
        var agentId = job.AgentId;
        var agentStatus = await context.Agents.AsNoTracking().Where(agent => agent.TenantId == tenantId && agent.Id == agentId)
            .Select(agent => (AgentStatus?)agent.Status).SingleOrDefaultAsync(cancellationToken);
        var seenSince = now - agentOfflineAfter;
        var agentOnline = agentStatus == AgentStatus.Active && await context.AgentConnectivity.AsNoTracking()
            .AnyAsync(record => record.TenantId == tenantId && record.AgentId == agentId && record.LastSeenAt >= seenSince, cancellationToken);
        var rows = await (from artifact in context.BackupArtifacts.AsNoTracking()
                          join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                          join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                          where artifact.TenantId == tenantId && run.JobId == jobId && attempt.Status == BackupStatus.Succeeded
                              && (artifact.Id == artifactId || artifact.BackupType == BackupTypes.Full
                                  && artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.Available))
                          select new { Artifact = artifact, Replicas = artifact.Replicas.ToList(), run.Configuration, Complete = run.SkippedFiles == null })
            .ToListAsync(cancellationToken);

        IEnumerable<BackupReplica> Usable(BackupArtifact artifact, IEnumerable<BackupReplica> replicas) => replicas.Where(replica =>
            replica.Status == BackupReplicaStatus.Available
            && BackupRetrievability.CanStillBeRetrieved(artifact, replica, agentId, agentStatus == AgentStatus.Revoked, now));

        var target = rows.SingleOrDefault(row => row.Artifact.Id == artifactId);
        if (target is null || !Usable(target.Artifact, target.Replicas).Any()) return new(BackupDeleteWarning.None);
        var downloadOnly = BackupArtifactEngine.IsPhysical(target.Artifact.SourceMetadataJson);
        var others = rows.Where(row => row != target
                && string.Equals(row.Configuration.Database, target.Configuration.Database, StringComparison.OrdinalIgnoreCase)
                && (!target.Complete || row.Complete)
                && (downloadOnly || !BackupArtifactEngine.IsPhysical(row.Artifact.SourceMetadataJson)))
            .OrderByDescending(row => row.Artifact.CreatedAt)
            .SelectMany(row => Usable(row.Artifact, row.Replicas))
            .OrderBy(replica => replica.ExecutionLocation == BackupStorageExecutionLocation.Agent ? 0
                : replica.StorageProvider == StorageProviderTypes.Central ? 1 : 2);

        string? unconfirmed = null;
        var silent = new HashSet<(string, string)>();
        foreach (var replica in others)
        {
            if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent)
            {
                if (agentOnline) return new(BackupDeleteWarning.None);
                unconfirmed ??= BackupDeletionCheck.AgentOffline;
                continue;
            }
            if (await ProbeRemainingAsync(replica, silent, cancellationToken)) return new(BackupDeleteWarning.None);
            unconfirmed ??= BackupDeletionCheck.StorageUnreachable;
        }
        return unconfirmed is null
            ? new(BackupDeleteWarning.LastBackup, downloadOnly ? BackupDeletionCheck.DownloadOnly : null)
            : new(BackupDeleteWarning.OthersUnconfirmed, unconfirmed);
    }

    private async Task<bool> ProbeRemainingAsync(BackupReplica replica, HashSet<(string, string)> silent, CancellationToken cancellationToken)
    {
        if (_confirmed.TryGetValue(replica.Id, out var known)) return known;
        var storage = (replica.StorageProvider, replica.StorageTarget);
        var deadline = Deadline(cancellationToken);
        if (deadline.IsCancellationRequested || silent.Contains(storage)) return false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        limit.CancelAfter(RemainingCopyProbeLimit);
        var probe = stored.IsStoredAsync(replica, limit.Token);
        try
        {
            return await probe.WaitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _ = probe.ContinueWith(static abandoned => abandoned.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            silent.Add(storage);
            return false;
        }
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
