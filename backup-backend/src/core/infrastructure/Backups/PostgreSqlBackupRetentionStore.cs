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
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Infrastructure.ManagedService;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlBackupRetentionStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant, IStoredObjectProbe probe,
    BackupRetentionOptions? retention = null, AgentConnectivityOptions? connectivity = null) : IBackupRetentionStore
{
    private PlatformDbContext Open(TenantId tenantId) => PlatformDbContext.ForTenant(options, tenant, tenantId);

    private const int MaxListLimit = 200;

    private const int MutationAttempts = 3;

    private static readonly TimeSpan DialogProbeBudget = TimeSpan.FromSeconds(10);

    public async Task<BackupDeletionCheck?> CheckDeleteAsync(TenantId tenantId, Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var attemptId = await context.BackupArtifacts.Where(entity => entity.TenantId == tenantId && entity.Id == artifactId)
            .Select(entity => (Guid?)entity.AttemptId).SingleOrDefaultAsync(cancellationToken);
        if (attemptId is null) return null;
        if (await RetentionPaths.JobIdAsync(context, tenantId, attemptId.Value, cancellationToken) is not { } jobId) return new(BackupDeleteWarning.None);
        var budget = (retention ?? new BackupRetentionOptions()).DeletionProbeBudget;
        using var decision = Decision(budget < DialogProbeBudget ? budget : DialogProbeBudget);
        return await decision.CheckRemainingAsync(context, tenantId, jobId, artifactId, now, cancellationToken);
    }

    private RetentionDecision Decision(TimeSpan budget) => new(probe, budget, (connectivity ?? new AgentConnectivityOptions()).OfflineTimeout);

    public async Task<BackupArtifactDeleteResult> RequestDeleteAsync(TenantId tenantId, Guid artifactId, Guid? requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken,
        BackupDeleteWarning? seenWarning = null)
    {
        BackupDeletionCheck? unseen = null;
        var result = await MutateArtifactAsync(tenantId, artifactId, (_, artifact, _) => Task.FromResult(artifact.RequestDelete(now, requestedByUserId)), cancellationToken,
            (context, artifact, outcome) =>
            {
                if (outcome != BackupArtifactDeleteOutcome.Requested) return;
                var actorId = requestedByUserId.HasValue ? new UserId(requestedByUserId.Value) : UserId.System;
                var actorKind = requestedByUserId.HasValue ? AuditActorKind.UserAdmin : AuditActorKind.System;
                context.RecordAudit(AuditEvent.Record(
                    now, actorId, actorKind, AuditActions.BackupArtifactDeleteRequested, tenantId,
                    "backup_artifact", artifactId.ToString("D"),
                    new Dictionary<string, object?>
                    {
                        ["result"] = "delete_pending",
                        ["reason"] = "Manual",
                        ["confirmedWarning"] = seenWarning is { } shown ? BackupDeletionCheck.Code(shown) : null
                    }));
            },
            refuse: async (context, artifact, token) =>
            {
                unseen = null;
                var requested = artifact.Replicas.Where(replica => replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified")
                    .Select(replica => replica.Id).ToArray();
                if (requested.Length == 0) return null;
                var jobId = await RetentionPaths.JobIdAsync(context, tenantId, artifact.AttemptId, token);
                if (jobId is null) return "restore_path";
                if (artifact.ChainId is not null && (await RetentionPaths.PinnedReplicaIdsAsync(context, tenantId, token)).Overlaps(requested)) return "restore_path";
                using var decision = Decision((retention ?? new BackupRetentionOptions()).DeletionProbeBudget);
                var approved = await decision.ApproveAsync(context, tenantId, jobId.Value, requested, byUser: true, now, token);
                if (!requested.All(approved.Contains)) return "restore_path";
                if (seenWarning is not { } seen) return null;
                var check = await decision.CheckRemainingAsync(context, tenantId, jobId.Value, artifactId, now, token);
                if (check.Warning <= seen) return null;
                unseen = check;
                return "warning_required";
            });
        if (result is null) return new BackupArtifactDeleteResult(BackupArtifactDeleteKind.NotFound, null);
        if (unseen is not null) return new BackupArtifactDeleteResult(BackupArtifactDeleteKind.WarningRequired, null, Check: unseen);
        if (result.Refusal is { } refusal) return new BackupArtifactDeleteResult(BackupArtifactDeleteKind.NeededByRestorePath, null, refusal);
        var kind = result.Outcome switch
        {
            BackupArtifactDeleteOutcome.Requested => BackupArtifactDeleteKind.Requested,
            BackupArtifactDeleteOutcome.AlreadyDeleted => BackupArtifactDeleteKind.AlreadyDeleted,
            _ => BackupArtifactDeleteKind.AlreadyInProgress
        };
        return new BackupArtifactDeleteResult(kind, result.Record);
    }

    public async Task<BackupArtifactCancelResult> CancelDeleteAsync(TenantId tenantId, Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken, Guid? requestedByUserId = null)
    {
        var result = await MutateArtifactAsync(tenantId, artifactId,
            async (context, artifact, token) => artifact.CancelDelete(now, retention: await RetentionPaths.PolicyAsync(context, tenantId, artifact.AttemptId, token)), cancellationToken,
            admit: (context, restored) => restored == 0 ? Task.FromResult(true) : PostgreSqlBackupAdmissionPolicy.FitsHardLimitAsync(context, tenantId, now, cancellationToken),
            onCommit: (context, artifact, restored) =>
            {
                if (restored == 0) return;
                var actorId = requestedByUserId.HasValue ? new UserId(requestedByUserId.Value) : UserId.System;
                var actorKind = requestedByUserId.HasValue ? AuditActorKind.UserAdmin : AuditActorKind.System;
                context.RecordAudit(AuditEvent.Record(
                    now, actorId, actorKind, AuditActions.BackupArtifactDeleteCancelled, tenantId,
                    "backup_artifact", artifactId.ToString("D"),
                    new Dictionary<string, object?> { ["result"] = "restored", ["replicasRestored"] = restored }));
            });
        if (result is null) return new BackupArtifactCancelResult(BackupArtifactCancelKind.NotFound, null);
        if (result.Refused) return new BackupArtifactCancelResult(BackupArtifactCancelKind.QuotaExceeded, null);
        return new BackupArtifactCancelResult(result.Outcome > 0 ? BackupArtifactCancelKind.Restored : BackupArtifactCancelKind.NothingToCancel, result.Record);
    }

    public async Task<BackupReplicaAbandonResult> AbandonDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = await MutateArtifactAsync(tenantId, artifactId,
            (_, artifact, _) => Task.FromResult(artifact.Replicas.SingleOrDefault(replica => replica.Id == replicaId) is { } replica
                ? replica.AbandonDelete(now) ? BackupReplicaAbandonKind.Abandoned : BackupReplicaAbandonKind.NotEligible
                : BackupReplicaAbandonKind.NotFound),
            cancellationToken,
            (context, artifact, outcome) =>
            {
                if (outcome != BackupReplicaAbandonKind.Abandoned) return;
                var replica = artifact.Replicas.Single(replica => replica.Id == replicaId);
                context.RecordAudit(AuditEvent.Record(now, new UserId(requestedByUserId), AuditActorKind.UserAdmin,
                    AuditActions.BackupReplicaDeleteAbandoned, tenantId, "backup_replica", replicaId.ToString("D"),
                    new Dictionary<string, object?> { ["artifactId"] = artifactId.ToString("D"), ["failureCode"] = replica.DeleteFailureCode, ["absenceVerified"] = false }));
            });
        return result is null
            ? new BackupReplicaAbandonResult(BackupReplicaAbandonKind.NotFound, null)
            : new BackupReplicaAbandonResult(result.Outcome, result.Record);
    }

    public async Task<BackupReplicaRetryResult> RetryDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = await MutateArtifactAsync(tenantId, artifactId,
            (_, artifact, _) => Task.FromResult(artifact.Replicas.SingleOrDefault(replica => replica.Id == replicaId) is { } replica
                ? replica.RetryDelete(now) ? BackupReplicaRetryKind.Retried : BackupReplicaRetryKind.NotEligible
                : BackupReplicaRetryKind.NotFound),
            cancellationToken,
            (context, artifact, outcome) =>
            {
                if (outcome != BackupReplicaRetryKind.Retried) return;
                var replica = artifact.Replicas.Single(replica => replica.Id == replicaId);
                context.RecordAudit(AuditEvent.Record(now, new UserId(requestedByUserId), AuditActorKind.UserAdmin,
                    AuditActions.BackupReplicaDeleteRetryRequested, tenantId, "backup_replica", replicaId.ToString("D"),
                    new Dictionary<string, object?> { ["artifactId"] = artifactId.ToString("D"), ["failureCode"] = replica.DeleteFailureCode, ["attempt"] = replica.DeleteAttempts }));
            });
        return result is null
            ? new BackupReplicaRetryResult(BackupReplicaRetryKind.NotFound, null)
            : new BackupReplicaRetryResult(result.Outcome, result.Record);
    }

    public async Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        return await RetentionArtifacts.GetAsync(context, tenantId, artifactId, cancellationToken);
    }

    public async Task<IReadOnlyList<BackupArtifactRecord>> ListArtifactsAsync(TenantId tenantId, Guid? jobId, int limit, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var artifacts = await context.BackupArtifacts.AsNoTracking().Include(entity => entity.Replicas)
            .Where(entity => entity.TenantId == tenantId && (jobId == null || context.BackupRunAttempts.Any(attempt =>
                attempt.Id == entity.AttemptId && attempt.TenantId == entity.TenantId && context.BackupRuns.Any(run =>
                    run.Id == attempt.RunId && run.TenantId == attempt.TenantId && run.JobId == jobId))))
            .OrderByDescending(entity => entity.AcceptedAt ?? entity.CreatedAt).ThenBy(entity => entity.Id)
            .Take(Math.Clamp(limit, 1, MaxListLimit)).AsSplitQuery().ToListAsync(cancellationToken);
        var owners = await RetentionArtifacts.ResolveOwnersAsync(context, tenantId, artifacts.Select(artifact => artifact.AttemptId).Distinct().ToArray(), cancellationToken);
        return artifacts.Select(artifact => RetentionArtifacts.ToRecord(artifact, owners)).ToList();
    }

    private sealed class ArtifactRow
    {
        public required Guid Id { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public required long SizeBytes { get; init; }
        public required string JobName { get; init; }
        public string? DatabaseName { get; init; }
        public string? FileName { get; init; }
        public required int StateRank { get; init; }
    }

    private static readonly string[] ArtifactStates = ["Available", "DeletePending", "Deleting", "DeleteFailed", "Deleted", "Unverified"];

    private static readonly SortMap<ArtifactRow> ArtifactSorts = SortMap<ArtifactRow>.Create()
        .Date("createdAt", row => row.CreatedAt)
        .Value("size", row => row.SizeBytes)
        .Value("status", row => row.StateRank)
        .Text("jobName", row => row.JobName)
        .Text("databaseName", row => row.DatabaseName);

    public async Task<PagedResult<BackupArtifactRecord>> QueryArtifactsAsync(TenantId tenantId, BackupArtifactQuery query, CancellationToken cancellationToken)
    {
        await using var context = Open(tenantId);
        var artifacts = context.BackupArtifacts.AsNoTracking().Where(artifact => artifact.TenantId == tenantId);
        if (query.From is { } from) artifacts = artifacts.Where(artifact => artifact.CreatedAt >= from.ToUniversalTime());
        if (query.To is { } to) artifacts = artifacts.Where(artifact => artifact.CreatedAt <= to.ToUniversalTime());
        var agentId = query.AgentId is { } agent ? new AgentId(agent) : (AgentId?)null;
        var rows = from artifact in artifacts
                   join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
                   join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
                   join job in context.BackupJobs.AsNoTracking() on new { run.JobId, run.TenantId } equals new { JobId = job.Id, job.TenantId }
                   where (query.JobId == null || run.JobId == query.JobId) && (agentId == null || run.AgentId == agentId)
                   select new ArtifactRow
                   {
                       Id = artifact.Id, CreatedAt = artifact.CreatedAt, SizeBytes = artifact.SizeBytes, JobName = job.Name, DatabaseName = run.Configuration.Database,
                       FileName = artifact.Replicas.OrderBy(replica => replica.CreatedAt).ThenBy(replica => replica.Id)
                           .Select(replica => Regex.Replace(replica.Key, "^.*/", "")).FirstOrDefault(),
                       StateRank = artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.Available && replica.VerificationState == "Verified") ? 0
                           : artifact.Replicas.Any() && artifact.Replicas.All(replica => replica.Status == BackupReplicaStatus.Deleted) ? 4
                           : artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeleteFailed && replica.DeleteFailureCode != null) ? 3
                           : artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.Deleting) ? 2
                           : artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeletePending) ? 1
                           : 5
                   };
        if (query.State is { } state)
        {
            var rank = Array.IndexOf(ArtifactStates, state);
            rows = rows.Where(row => row.StateRank == rank);
        }
        var page = await rows
            .ApplySearch(query.List, row => row.JobName, row => row.DatabaseName, row => row.FileName)
            .ApplySort(ArtifactSorts, query.List, "createdAt", row => row.Id)
            .ToPagedResultAsync(query.List, cancellationToken);
        var ids = page.Items.Select(row => row.Id).ToArray();
        var loaded = (await context.BackupArtifacts.AsNoTracking().Include(artifact => artifact.Replicas)
            .Where(artifact => artifact.TenantId == tenantId && ids.Contains(artifact.Id)).AsSplitQuery().ToListAsync(cancellationToken)).ToDictionary(artifact => artifact.Id);
        var owners = await RetentionArtifacts.ResolveOwnersAsync(context, tenantId, loaded.Values.Select(artifact => artifact.AttemptId).Distinct().ToArray(), cancellationToken);
        return new([.. ids.Select(id => RetentionArtifacts.ToRecord(loaded[id], owners))], page.TotalCount, page.Page, page.PageSize);
    }

    private sealed record Mutation<TOutcome>(TOutcome Outcome, BackupArtifactRecord? Record, bool Refused = false, string? Refusal = null);

    private async Task<Mutation<TOutcome>?> MutateArtifactAsync<TOutcome>(TenantId tenantId, Guid artifactId, Func<PlatformDbContext, BackupArtifact, CancellationToken, Task<TOutcome>> mutate, CancellationToken cancellationToken, Action<PlatformDbContext, BackupArtifact, TOutcome>? onCommit = null,
        Func<PlatformDbContext, TOutcome, Task<bool>>? admit = null, Func<PlatformDbContext, BackupArtifact, CancellationToken, Task<string?>>? refuse = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var context = Open(tenantId);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await RetentionArtifacts.LockRetentionAsync(context, tenantId, cancellationToken);
            if (!await RetentionArtifacts.LockArtifactAsync(context, tenantId, artifactId, skipLocked: false, cancellationToken)) return null;
            var artifact = await context.BackupArtifacts.Include(entity => entity.Replicas)
                .SingleOrDefaultAsync(entity => entity.TenantId == tenantId && entity.Id == artifactId, cancellationToken);
            if (artifact is null) return null;
            if (refuse is not null && await refuse(context, artifact, cancellationToken) is { } refusal)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new Mutation<TOutcome>(default!, null, Refusal: refusal);
            }
            var outcome = await mutate(context, artifact, cancellationToken);
            onCommit?.Invoke(context, artifact, outcome);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MutationAttempts)
            {
                continue;
            }
            if (admit is not null && !await admit(context, outcome))
            {
                await transaction.RollbackAsync(cancellationToken);
                return new Mutation<TOutcome>(outcome, null, Refused: true);
            }
            await transaction.CommitAsync(cancellationToken);
            var owners = await RetentionArtifacts.ResolveOwnersAsync(context, tenantId, [artifact.AttemptId], cancellationToken);
            return new Mutation<TOutcome>(outcome, RetentionArtifacts.ToRecord(artifact, owners));
        }
    }
}
