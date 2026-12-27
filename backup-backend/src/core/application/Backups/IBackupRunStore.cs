using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record BackupLeaseCommand(TenantId TenantId, AgentId AgentId, Guid AttemptId, Guid LeaseToken, DateTimeOffset Now)
{
    public string? SoftwareVersion { get; init; }
    public string? ProtocolVersion { get; init; }
    public string? Platform { get; init; }

    public Guid? UploadId { get; init; }
}
public sealed record BackupProgress(string Stage, double? Percent)
{
    public BackupPlatform.Contracts.Backups.TransferCheckpointContract? Checkpoint { get; init; }
}
public sealed record BackupCompletion(string Outcome, string? ReasonCode, BackupArtifactResult? Artifact, IReadOnlyList<BackupDestinationReport>? Destinations = null, long? StagingNeededBytes = null, long? StagingAvailableBytes = null, string? FailureDetail = null,
    BackupPlatform.Domain.Backups.BackupSkippedFiles? SkippedFiles = null);
public sealed record BackupArtifactResult(long SizeBytes, string SourceChecksum, string ArtifactChecksum, string ChecksumAlgorithm, DateTimeOffset CreatedAt, string SourceMetadataJson, string AppliedOptionsJson, IReadOnlyList<BackupReplicaResult> Replicas,
    string Format = BackupArtifact.PlainFormat, string? EncryptionKeyId = null, int? EncryptionKeyVersion = null, string? EncryptionWrappedDekBase64 = null, string? EncryptionRecipientsJson = null,
    BackupPlatform.Contracts.Backups.BackupChainMetadata? ChainMetadata = null);
public sealed record BackupReplicaResult(string StorageProvider, string StorageTarget, string Key, long SizeBytes, string Checksum, string ChecksumAlgorithm, string VerificationState, string VerificationMethod, DateTimeOffset CreatedAt, DateTimeOffset? VerifiedAt, Guid? StorageConnectionId = null);
public sealed record BackupDestinationReport(string StorageProvider, Guid? StorageConnectionId, string State, string Upload, string Verification, string? FailureCode, string? Key, bool ObjectMayRemain, DateTimeOffset StartedAt, DateTimeOffset CompletedAt);
public sealed record BackupTransferIntent(Guid StorageConnectionId, string Key, long SizeBytes, string Checksum);
public sealed record BackupClaim(BackupRun Run, BackupRunAttempt Attempt)
{
    public long? MaxArtifactBytes { get; init; }
    public bool QuotaDecisionRequired { get; init; }
}
public sealed record BackupLeaseResult(DateTimeOffset LeaseExpiresAt, bool CancellationRequested, bool PauseRequested = false);
public enum BackupMutationResult { Accepted, NotFound, Conflict }
public sealed record BackupQuotaReservationResult(BackupMutationResult Mutation, bool Allowed);

public enum BackupStartOutcome
{
    Started,
    Replayed,
    NotFound,
    SkippedOverlap,
    AdmissionDenied
}
public sealed record BackupStartResult(BackupStartOutcome Outcome, BackupRun? Run, Guid? ActiveRunId = null, string? DenialCode = null);

public enum BackupRetryOutcome
{
    Started,
    NotFound,
    JobArchived,
    JobDisabled,
    Succeeded,
    Cancelled,
    InProgress,
    AttemptsExhausted,
    OverlapActive
}
public sealed record BackupRetryResult(BackupRetryOutcome Outcome, BackupRun? Run);

public sealed record BackupRetryStarted(Guid RunId, AgentId AgentId);

public sealed record BackupJobUpdate(string Name, AgentId AgentId, BackupConfiguration Configuration, BackupRetryPolicy? RetryPolicy, BackupOverlapPolicy? OverlapPolicy,
    Action<BackupJob>? ApplyUnderLock = null, Action<BackupJob>? ObserveBeforeUpdate = null, uint? ExpectedVersion = null);

public interface IBackupRunStore
{
    Task<BackupJob?> CreateJobAsync(BackupJob job, CancellationToken cancellationToken, UserId? actor = null);
    Task<BackupJob?> FindJobByIdempotencyKeyAsync(TenantId tenantId, string idempotencyKey, CancellationToken cancellationToken);
    Task<BackupJob?> GetJobAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken);
    Task<BackupJob?> UpdateJobAsync(TenantId tenantId, Guid jobId, BackupJobUpdate update, CancellationToken cancellationToken, UserId? actor = null, DateTimeOffset? now = null);
    Task<BackupStartResult> StartRunAsync(TenantId tenantId, Guid jobId, string idempotencyKey, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null, string backupType = BackupTypes.Full);
    Task<BackupRun?> GetRunAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken);
    Task<BackupRun?> RequestCancellationAsync(TenantId tenantId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
    Task<BackupRetryResult> RetryRunAsync(TenantId tenantId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
    Task<BackupMutationResult> SetPauseAsync(TenantId tenantId, Guid runId, bool resume, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
}

public interface IBackupRunPlatformStore
{
    Task<BackupJob?> GetJobAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<TransferCheckpoint>> GetCheckpointsAsync(TenantId tenantId, Guid attemptId, CancellationToken cancellationToken);
    Task<TenantId?> FindRunTenantAsync(Guid runId, CancellationToken cancellationToken);
    Task<BackupClaim?> ClaimNextAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<BackupClaim?> GetAttemptAsync(TenantId tenantId, AgentId agentId, Guid attemptId, CancellationToken cancellationToken);
    Task<BackupMutationResult> StartAttemptAsync(BackupLeaseCommand command, CancellationToken cancellationToken);
    Task<BackupQuotaReservationResult> AdjustQuotaReservationAsync(BackupLeaseCommand command, long sizeBytes, CancellationToken cancellationToken);
    Task<BackupQuotaReservationResult> DecideMeasuredSizeAsync(BackupLeaseCommand command, long sizeBytes, CancellationToken cancellationToken);
    Task<BackupLeaseResult?> RenewLeaseAsync(BackupLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<BackupMutationResult> RecordTransferAsync(BackupLeaseCommand command, BackupTransferIntent transfer, CancellationToken cancellationToken);
    Task<BackupMutationResult> ReportProgressAsync(BackupLeaseCommand command, BackupProgress progress, CancellationToken cancellationToken);
    Task<BackupMutationResult> CompleteAttemptAsync(BackupLeaseCommand command, BackupCompletion completion, CancellationToken cancellationToken);
    Task<int> ExpireStaleAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupRetryStarted>> StartDueRetriesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupRetryStarted>> ResumeDueNetworkPausesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task ReconcileCapacityAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
