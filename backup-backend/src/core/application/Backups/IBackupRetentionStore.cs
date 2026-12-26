using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record BackupArtifactRecord(BackupArtifact Artifact, Guid RunId, Guid JobId,
    string? JobName = null, string? DatabaseName = null, string? AgentName = null, Guid? AgentId = null, BackupConfiguration? Snapshot = null, BackupRetentionPolicy? RetentionPolicy = null);

public sealed record BackupArtifactQuery(ListQuery List, Guid? JobId = null, Guid? AgentId = null, string? State = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null);

public sealed record ClaimedReplicaDeletion(
    Guid ReplicaId, TenantId TenantId, Guid ArtifactId, string StorageProvider, string StorageTarget, string Key, Guid LeaseToken, int Attempt);

public enum BackupArtifactDeleteKind { NotFound = 1, Requested, AlreadyInProgress, AlreadyDeleted, NeededByRestorePath, WarningRequired }
public sealed record BackupArtifactDeleteResult(BackupArtifactDeleteKind Kind, BackupArtifactRecord? Artifact, string? Reason = null, BackupDeletionCheck? Check = null);

public enum BackupDeleteWarning { None = 0, OthersUnconfirmed, LastBackup }
public sealed record BackupDeletionCheck(BackupDeleteWarning Warning, string? Reason = null)
{
    public const string AgentOffline = "agent_offline";
    public const string StorageUnreachable = "storage_unreachable";
    public const string DownloadOnly = "download_only";
    public const string LastBackupCode = "last_backup";
    public const string OthersUnconfirmedCode = "other_backups_unconfirmed";

    public static string? Code(BackupDeleteWarning warning) => warning switch
    {
        BackupDeleteWarning.LastBackup => LastBackupCode,
        BackupDeleteWarning.OthersUnconfirmed => OthersUnconfirmedCode,
        _ => null
    };
}

public enum BackupArtifactCancelKind { NotFound = 1, Restored, NothingToCancel, QuotaExceeded }
public sealed record BackupArtifactCancelResult(BackupArtifactCancelKind Kind, BackupArtifactRecord? Artifact);

public enum BackupReplicaAbandonKind { NotFound = 1, Abandoned, NotEligible }
public sealed record BackupReplicaAbandonResult(BackupReplicaAbandonKind Kind, BackupArtifactRecord? Artifact);

public enum BackupReplicaRetryKind { NotFound = 1, Retried, NotEligible }
public sealed record BackupReplicaRetryResult(BackupReplicaRetryKind Kind, BackupArtifactRecord? Artifact);

public sealed record BackupRetentionApplication(int ArtifactsExamined, int ReplicasMoved, Guid? Next = null);

public sealed record BackupAttemptActivity(Guid AttemptId, TenantId TenantId, Guid JobId, Guid RunId, BackupStatus AttemptStatus, BackupStatus RunStatus)
{
    public bool RunIsActive => RunStatus is BackupStatus.Pending or BackupStatus.Leased or BackupStatus.Running or BackupStatus.RetryPending or BackupStatus.Paused;

    public bool AttemptIsLive => AttemptStatus is BackupStatus.Pending or BackupStatus.Leased or BackupStatus.Running or BackupStatus.Paused;

    public bool RepairIsActive { get; init; }
}
public sealed record ClaimedStorageCleanup(
    Guid Id, TenantId TenantId, Guid JobId, Guid RunId, Guid AttemptId, string StorageProvider, string StorageName,
    string TargetIdentity, string Key, bool IsPartial, Guid LeaseToken);

public sealed record PendingStorageCleanup(
    Guid Id, TenantId TenantId, Guid JobId, Guid RunId, Guid AttemptId, string StorageProvider, string StorageName,
    string TargetIdentity, string Key, bool IsPartial);

public interface IBackupRetentionStore
{
    Task<BackupArtifactDeleteResult> RequestDeleteAsync(TenantId tenantId, Guid artifactId, Guid? requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken,
        BackupDeleteWarning? seenWarning = null);
    Task<BackupDeletionCheck?> CheckDeleteAsync(TenantId tenantId, Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupArtifactCancelResult> CancelDeleteAsync(TenantId tenantId, Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken, Guid? requestedByUserId = null);
    Task<BackupReplicaAbandonResult> AbandonDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupReplicaRetryResult> RetryDeleteAsync(TenantId tenantId, Guid artifactId, Guid replicaId, Guid requestedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupArtifactRecord>> ListArtifactsAsync(TenantId tenantId, Guid? jobId, int limit, CancellationToken cancellationToken);
    Task<PagedResult<BackupArtifactRecord>> QueryArtifactsAsync(TenantId tenantId, BackupArtifactQuery query, CancellationToken cancellationToken);
}

public interface IBackupRetentionPlatformStore
{
    Task<BackupRetentionApplication> ApplyExpiredRetentionAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken, Guid? afterJobId = null);
    Task<IReadOnlyList<ClaimedReplicaDeletion>> ClaimDueDeletionsAsync(string owner, DateTimeOffset now, TimeSpan lease, int limit, CancellationToken cancellationToken);
    Task<TimeSpan?> RemainingDeletionLeaseAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> CompleteDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> FailDeletionAsync(Guid replicaId, Guid leaseToken, DateTimeOffset now, string failureCode, DateTimeOffset? nextAttemptAt, CancellationToken cancellationToken);
    Task<BackupArtifactRecord?> GetArtifactAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken);
    Task<IReadOnlySet<string>> FindReferencedKeysAsync(string storageProvider, IReadOnlyCollection<string> keys, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, BackupAttemptActivity>> GetAttemptActivityAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken);
    Task<ClaimedStorageCleanup?> BeginSweptDeletionAsync(
        string storageProvider, string storageName, TenantId? storageScope, ManagedStorageKey key, string objectKey,
        DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<IReadOnlyList<PendingStorageCleanup>> ListPendingSweptDeletionsAsync(
        string storageProvider, string storageName, TenantId? storageScope, DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task<ClaimedStorageCleanup?> ClaimPendingSweptDeletionAsync(
        Guid cleanupId, TenantId? storageScope, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<bool> CompleteSweptDeletionAsync(Guid cleanupId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> PruneScheduleOccurrencesAsync(DateTimeOffset decidedBefore, int limit, CancellationToken cancellationToken);
}
