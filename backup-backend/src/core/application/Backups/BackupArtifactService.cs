using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Application.Backups;

public sealed record ArtifactDeleteResponse(BackupArtifactDeleteKind Kind, BackupArtifactView? Artifact, string? Reason = null, BackupDeletionCheck? Check = null);
public sealed record BackupDeletionCheckView(string? Warning, string? Reason);
public sealed record ArtifactCancelDeleteResponse(BackupArtifactCancelKind Kind, BackupArtifactView? Artifact);
public sealed record ArtifactAbandonDeleteResponse(BackupReplicaAbandonKind Kind, BackupArtifactView? Artifact);
public sealed record ArtifactRetryDeleteResponse(BackupReplicaRetryKind Kind, BackupArtifactView? Artifact);

public sealed class BackupArtifactService(IBackupRetentionStore store, IBackupScheduleStore jobs, BackupRetentionOptions options, TimeProvider time)
{
    private const int MaxListLimit = 200;

    public async Task<BackupArtifactView?> GetAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        ToView(await store.GetArtifactAsync(tenantId, artifactId, cancellationToken));

    public async Task<IReadOnlyList<BackupArtifactView>> ListAsync(TenantId tenantId, Guid? jobId, int limit, CancellationToken cancellationToken)
    {
        var records = await store.ListArtifactsAsync(tenantId, jobId, Math.Clamp(limit, 1, MaxListLimit), cancellationToken);
        return [.. records.Select(Map)];
    }

    public async Task<PagedResult<BackupArtifactView>> QueryAsync(TenantId tenantId, BackupArtifactQuery query, CancellationToken cancellationToken)
    {
        var result = await store.QueryArtifactsAsync(tenantId, query, cancellationToken);
        return new([.. result.Items.Select(Map)], result.TotalCount, result.Page, result.PageSize);
    }

    public async Task<ArtifactDeleteResponse> RequestDeleteAsync(TenantId tenantId, Guid artifactId, Guid? requestedByUserId, CancellationToken cancellationToken,
        BackupDeleteWarning seenWarning = BackupDeleteWarning.None)
    {
        var result = await store.RequestDeleteAsync(tenantId, artifactId, requestedByUserId, time.GetUtcNow(), cancellationToken, seenWarning);
        return new ArtifactDeleteResponse(result.Kind, ToView(result.Artifact), result.Reason, result.Check);
    }

    public Task<BackupDeletionCheck?> CheckDeleteAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        store.CheckDeleteAsync(tenantId, artifactId, time.GetUtcNow(), cancellationToken);

    public async Task<ArtifactCancelDeleteResponse> CancelDeleteAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken, Guid? requestedByUserId = null)
    {
        var result = await store.CancelDeleteAsync(tenantId, artifactId, time.GetUtcNow(), cancellationToken, requestedByUserId);
        return new ArtifactCancelDeleteResponse(result.Kind, ToView(result.Artifact));
    }

    public async Task<ArtifactAbandonDeleteResponse> AbandonDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, CancellationToken cancellationToken)
    {
        var result = await store.AbandonDeleteAsync(tenantId, artifactId, replicaId, requestedByUserId, time.GetUtcNow(), cancellationToken);
        return new ArtifactAbandonDeleteResponse(result.Kind, ToView(result.Artifact));
    }

    public async Task<ArtifactRetryDeleteResponse> RetryDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, CancellationToken cancellationToken)
    {
        var result = await store.RetryDeleteAsync(tenantId, artifactId, replicaId, requestedByUserId, time.GetUtcNow(), cancellationToken);
        return new ArtifactRetryDeleteResponse(result.Kind, ToView(result.Artifact));
    }

    public async Task<BackupJobView?> ChangeJobRetentionAsync(TenantId tenantId, Guid jobId, BackupRetentionPolicyRequest request, CancellationToken cancellationToken, UserId? actor = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = time.GetUtcNow();
        var job = await jobs.ModifyJobAsync(tenantId, jobId, target => target.ChangeRetention(BackupOrchestrator.ToDomain(request, options, target.RetentionPolicy)), cancellationToken, actor, now, BackupVersion.Parse(request.Version));
        return job is null ? null : BackupOrchestrator.ToView(job, now);
    }

    private static BackupArtifactView? ToView(BackupArtifactRecord? record) => record is null ? null : Map(record);

    private static BackupArtifactView Map(BackupArtifactRecord record)
    {
        var artifact = record.Artifact;
        var state = artifact.State == BackupArtifactState.Available ? "Available"
            : artifact.State == BackupArtifactState.Deleted ? "Deleted"
            : artifact.State == BackupArtifactState.Unverified ? "Unverified"
            : artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeleteFailed && replica.DeleteFailureCode is not null) ? "DeleteFailed"
            : artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.Deleting) ? "Deleting"
            : "DeletePending";
        return BackupOrchestrator.ToView(artifact, record.RetentionPolicy, record.RunId, record.JobId, record.Snapshot) with
        {
            State = state,
            JobName = record.JobName,
            DatabaseName = record.DatabaseName,
            AgentName = record.AgentName,
            AgentId = record.AgentId,
            CancelDeleteAllowed = artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeletePending && replica.VerificationState == "Verified")
        };
    }
}
