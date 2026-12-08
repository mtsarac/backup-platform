using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

/// <summary>An artifact with the run and job it belongs to; the replicas are loaded.</summary>
public sealed record BackupArtifactRecord(BackupArtifact Artifact, Guid RunId, Guid JobId,
    string? JobName = null, string? DatabaseName = null, string? AgentName = null, Guid? AgentId = null, BackupConfiguration? Snapshot = null);

/// <summary>
/// The artifacts a tenant can list, newest first by default. <see cref="List"/> carries paging, search (job name, database name, stored file name) and sort
/// (<c>createdAt</c>, <c>size</c>, <c>status</c>, <c>jobName</c>, <c>databaseName</c>). Created-at bounds are inclusive UTC instants; there is no history cutoff.
/// </summary>
public sealed record BackupArtifactQuery(ListQuery List, Guid? JobId = null, Guid? AgentId = null, string? State = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null);

/// <summary>One replica a worker now owns the delete of. The location is the PERSISTED reference, never a caller-supplied one.</summary>
/// <param name="LeaseToken">Fences this delete: only the holder may complete or fail it.</param>
/// <param name="Attempt">How many delete attempts this replica has started, this one included (1 on the first).</param>
public sealed record ClaimedReplicaDeletion(
    Guid ReplicaId, TenantId TenantId, Guid ArtifactId, string StorageProvider, string StorageTarget, string Key, Guid LeaseToken, int Attempt);

public enum BackupArtifactDeleteKind { NotFound = 1, Requested, AlreadyInProgress, AlreadyDeleted }
public sealed record BackupArtifactDeleteResult(BackupArtifactDeleteKind Kind, BackupArtifactRecord? Artifact);

public enum BackupArtifactCancelKind { NotFound = 1, Restored, NothingToCancel, QuotaExceeded }
public sealed record BackupArtifactCancelResult(BackupArtifactCancelKind Kind, BackupArtifactRecord? Artifact);

public enum BackupReplicaAbandonKind { NotFound = 1, Abandoned, NotEligible }
public sealed record BackupReplicaAbandonResult(BackupReplicaAbandonKind Kind, BackupArtifactRecord? Artifact);

public enum BackupReplicaRetryKind { NotFound = 1, Retried, NotEligible }
public sealed record BackupReplicaRetryResult(BackupReplicaRetryKind Kind, BackupArtifactRecord? Artifact);

/// <summary>What the retention scan did in one batch.</summary>
/// <param name="ArtifactsExamined">Expired, unpinned artifacts the batch looked at; a full batch means there may be more.</param>
/// <param name="ReplicasMoved">Replicas that entered DeletePending.</param>
public sealed record BackupRetentionApplication(int ArtifactsExamined, int ReplicasMoved);

/// <summary>What the database knows about an attempt, for deciding whether a stored file may belong to live work.</summary>
public sealed record BackupAttemptActivity(Guid AttemptId, TenantId TenantId, Guid JobId, Guid RunId, BackupStatus AttemptStatus, BackupStatus RunStatus)
{
    /// <summary>
    /// Whether anything about the attempt's run is still in flight: queued, leased, running or waiting for a retry. Files of such a run are never
    /// cleaned up, including those of an attempt of it that already failed.
    /// </summary>
    public bool RunIsActive => RunStatus is BackupStatus.Pending or BackupStatus.Leased or BackupStatus.Running or BackupStatus.RetryPending or BackupStatus.Paused;

    /// <summary>The attempt itself holds (or may still use) a lease.</summary>
    public bool AttemptIsLive => AttemptStatus is BackupStatus.Pending or BackupStatus.Leased or BackupStatus.Running or BackupStatus.Paused;

    /// <summary>A repair may still be writing files of an otherwise terminal backup attempt.</summary>
    public bool RepairIsActive { get; init; }
}
public sealed record ClaimedStorageCleanup(
    Guid Id, TenantId TenantId, Guid JobId, Guid RunId, Guid AttemptId, string StorageProvider, string StorageName,
    string TargetIdentity, string Key, bool IsPartial, Guid LeaseToken);

public sealed record PendingStorageCleanup(
    Guid Id, TenantId TenantId, Guid JobId, Guid RunId, Guid AttemptId, string StorageProvider, string StorageName,
    string TargetIdentity, string Key, bool IsPartial);

/// <summary>Artifact listing, lookup and manual delete of the request's tenant (filtered tenant context). Retention scans, delete workers and the storage sweeper are <see cref="IBackupRetentionPlatformStore"/>.</summary>
public interface IBackupRetentionStore
{
    /// <summary>Manual delete: soft delete (DeletePending with the grace period). Never physical.</summary>
    Task<BackupArtifactDeleteResult> RequestDeleteAsync(TenantId tenantId, Guid artifactId, Guid? requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>DeletePending back to Available. Refused once a physical delete has begun. Race-safe against the delete workers and against the retention scan.</summary>
    Task<BackupArtifactCancelResult> CancelDeleteAsync(TenantId tenantId, Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken, Guid? requestedByUserId = null);
    Task<BackupReplicaAbandonResult> AbandonDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupReplicaRetryResult> RetryDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken);
    /// <summary>Newest first (by acceptance), optionally of one job. Includes artifacts whose replicas are all Deleted: history is never dropped.</summary>
    Task<IReadOnlyList<BackupArtifactRecord>> ListArtifactsAsync(TenantId tenantId, Guid? jobId, int limit, CancellationToken cancellationToken);
    Task<PagedResult<BackupArtifactRecord>> QueryArtifactsAsync(TenantId tenantId, BackupArtifactQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Durable retention state transitions and the queries the sweeps need. Every method is atomic and safe to call from any number of backend
/// nodes at once: eligibility is decided by the database inside the same statement or transaction that applies it, never by a read that
/// can go stale. Tenant-scoped operations never reveal that an id exists in another tenant.
/// </summary>
/// <remarks>Retention scans, delete workers and the storage sweeper run unfiltered by tenant; <see cref="GetArtifactAsync"/> also serves agent-driven flows that name the tenant from the agent's identity.</remarks>
public interface IBackupRetentionPlatformStore
{
    /// <summary>
    /// Moves every Available replica of up to <paramref name="limit"/> expired, unpinned artifacts to DeletePending (soft delete) with the artifact's
    /// own grace period. Idempotent; concurrent nodes never act on the same artifact at once.
    /// </summary>
    Task<BackupRetentionApplication> ApplyExpiredRetentionAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    /// <summary>
    /// Atomically claims due backend replicas and durably dispatches due agent replicas. Only backend replicas are returned for physical IO.
    /// Active agent leases are never taken by a backend worker; unclaimed dispatches are checked again at a bounded cadence.
    /// <paramref name="dispatchExternalToAgents"/> also dispatches SFTP and Google Drive replicas to agents instead of returning them for backend IO
    /// (the backend then holds no credential for them; shortcut: the backend-IO branch stays only until the relay cutover).
    /// </summary>
    Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimDueDeletionsAsync(string owner, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken cancellationToken,
        bool dispatchExternalToAgents = false);
    /// <summary>Records verified absence as Deleted. False when the lease token no longer matches or the replica is not Deleting.</summary>
    Task<bool> CompleteDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Marks the delete failed and schedules its retry, or stops retrying when <paramref name="nextAttemptAt"/> is null. False when the lease token no longer matches.</summary>
    Task<bool> FailDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, string failureCode, DateTimeOffset? nextAttemptAt, CancellationToken cancellationToken);
    Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken);
    /// <summary>Of <paramref name="keys"/>, those some replica of ANY status references under <paramref name="storageProvider"/>, in any tenant.</summary>
    Task<IReadOnlySet<string>> FindReferencedKeysAsync(string storageProvider, IReadOnlyCollection<string> keys, CancellationToken cancellationToken);
    /// <summary>The attempts among <paramref name="attemptIds"/> that exist, with the state of their run. Unknown ids are simply absent.</summary>
    Task<IReadOnlyDictionary<Guid, BackupAttemptActivity>> GetAttemptActivityAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken);
    /// <summary>Persists durable cleanup intent before physical delete; recovers or claims an existing record if already present.</summary>
    Task<ClaimedStorageCleanup?> BeginSweptDeletionAsync(
        string storageProvider, string storageName, TenantId? storageScope, ManagedStorageKey key, string objectKey,
        DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    /// <summary>Lists pending sweep cleanups that can be recovered or retried for the storage.</summary>
    Task<IReadOnlyList<PendingStorageCleanup>> ListPendingSweptDeletionsAsync(
        string storageProvider, string storageName, TenantId? storageScope, DateTimeOffset now, int limit, CancellationToken cancellationToken);
    /// <summary>Re-claims an existing pending sweep cleanup under a fresh lease token.</summary>
    Task<ClaimedStorageCleanup?> ClaimPendingSweptDeletionAsync(
        Guid cleanupId, TenantId? storageScope, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    /// <summary>Records verified absence and marks the cleanup completed, appending the opaque audit event atomically.</summary>
    Task<bool> CompleteSweptDeletionAsync(Guid cleanupId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>
    /// Deletes up to <paramref name="limit"/> decided schedule occurrences whose decision is older than <paramref name="decidedBefore"/>, except the
    /// newest occurrence of every job (the scheduler's watermark) and any occurrence whose run has not finished. Returns the rows deleted.
    /// BackupRuns and their audit data are never touched.
    /// </summary>
    Task<int> PruneScheduleOccurrencesAsync(DateTimeOffset decidedBefore, int limit, CancellationToken cancellationToken);
}
