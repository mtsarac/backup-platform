using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal enum RetentionStage
{
    Mark,
    ManualMark,
    Claim
}

internal static class RetentionDeletionGate
{
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(30);

    internal static async Task<IReadOnlySet<Guid>> ApproveAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, IReadOnlyCollection<Guid> replicaIds,
        RetentionStage stage, DateTimeOffset now, Func<BackupReplica, CancellationToken, Task<bool>>? isStored, CancellationToken cancellationToken)
    {
        await context.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup_jobs WHERE \"Id\" = {jobId} AND \"TenantId\" = {tenantId.Value} FOR SHARE")
            .ToListAsync(cancellationToken);
        var job = await context.BackupJobs.AsNoTracking().SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == jobId, cancellationToken);
        if (job is null) return new HashSet<Guid>();
        var agentId = job.AgentId;
        var direct = await context.AgentCapabilities.AsNoTracking().AnyAsync(capability => capability.TenantId == tenantId && capability.AgentId == agentId
            && capability.Identifier == TaskStorageProtocol.DirectCapability && capability.Support == CapabilitySupport.Supported, cancellationToken);
        var revoked = await context.Agents.AsNoTracking().AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Revoked,
            cancellationToken);
        var rows = await (from artifact in context.BackupArtifacts.AsNoTracking()
                          join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                          join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                          where artifact.TenantId == tenantId && run.JobId == jobId
                          select new { Artifact = artifact, Replicas = artifact.Replicas.ToList(), attempt.Status })
            .ToListAsync(cancellationToken);
        var members = await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId, DateTimeOffset.MinValue, now, now, cancellationToken);
        var placed = members.Select(member => member.ArtifactId).ToHashSet();
        var replicas = rows.SelectMany(row => row.Replicas).ToDictionary(replica => replica.Id);

        bool Committed(BackupReplica replica) => replica.Status is BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed
            || stage != RetentionStage.Claim && replica.Status == BackupReplicaStatus.DeletePending;

        var backups = rows.Select(row => new RetentionBackup(row.Artifact.Id, row.Artifact.AcceptedAt ?? row.Artifact.CreatedAt,
            row.Status == BackupStatus.Succeeded, row.Artifact.ChainId is not null && !placed.Contains(row.Artifact.Id),
            [.. row.Replicas.Where(replica => replica.VerificationState == "Verified" && replica.Status is not (BackupReplicaStatus.Deleted or BackupReplicaStatus.Quarantined))
                .Select(replica => new RetentionCopy(replica.Id,
                    !revoked && RestoreSourceEvaluator.Readability(row.Artifact, replica, agentId, direct, allowChainTypes: true).Eligible,
                    replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && !Committed(replica), Committed(replica),
                    replica.DeleteReason == BackupDeleteReason.Manual || stage == RetentionStage.ManualMark && replicaIds.Contains(replica.Id)))])).ToList();
        var policy = job.RetentionPolicy;
        var keepFrom = policy.Enabled ? now - policy.KeepFor : DateTimeOffset.MinValue;
        var gate = new RetentionGate(members, backups, keepFrom, now);
        var copies = backups.SelectMany(backup => backup.Copies.Select(copy => (Backup: backup, Copy: copy))).ToDictionary(pair => pair.Copy.ReplicaId);
        var unverified = replicaIds.Where(id => replicas.TryGetValue(id, out var replica) && replica.VerificationState != "Verified").ToArray();
        var requested = replicaIds.Where(copies.ContainsKey)
            .OrderBy(id => copies[id].Copy.Justifies).ThenBy(id => copies[id].Copy.Readable).ThenBy(id => copies[id].Backup.FinishedAt).ThenBy(id => id).ToList();

        if (isStored is not null)
        {
            var missing = new HashSet<Guid>();
            foreach (var id in gate.Witnesses(requested))
            {
                if (!await ConfirmAsync(isStored, replicas[id], cancellationToken)) missing.Add(id);
            }

            if (missing.Count != 0)
            {
                gate = new RetentionGate(members, [.. backups.Select(backup => backup with
                {
                    Copies = [.. backup.Copies.Select(copy => missing.Contains(copy.ReplicaId) ? copy with { Justifies = false } : copy)]
                })], keepFrom, now);
            }
        }

        return new HashSet<Guid>([.. unverified, .. gate.Approve(requested)]);
    }

    private static async Task<bool> ConfirmAsync(Func<BackupReplica, CancellationToken, Task<bool>> isStored, BackupReplica replica, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ConfirmTimeout);
        try
        {
            return await isStored(replica, limit.Token);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
