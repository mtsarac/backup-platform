using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record BackupLeaseCommand(TenantId TenantId, AgentId AgentId, Guid AttemptId, Guid LeaseToken, DateTimeOffset Now)
{
    public string? SoftwareVersion { get; init; }
    public string? ProtocolVersion { get; init; }
    public string? Platform { get; init; }

    /// <summary>Which concurrent upload of the attempt an upload-bandwidth call is about; null means the attempt's only upload. Each upload holds its own slice of the tenant limit.</summary>
    public Guid? UploadId { get; init; }
}
public sealed record BackupProgress(string Stage, double? Percent)
{
    public BackupPlatform.Contracts.Backups.TransferCheckpointContract? Checkpoint { get; init; }
}
public sealed record BackupCompletion(string Outcome, string? ReasonCode, BackupArtifactResult? Artifact, IReadOnlyList<BackupDestinationReport>? Destinations = null, long? StagingNeededBytes = null, long? StagingAvailableBytes = null);
public sealed record BackupArtifactResult(long SizeBytes, string SourceChecksum, string ArtifactChecksum, string ChecksumAlgorithm, DateTimeOffset CreatedAt, string SourceMetadataJson, string AppliedOptionsJson, IReadOnlyList<BackupReplicaResult> Replicas,
    string Format = BackupArtifact.PlainFormat, string? EncryptionKeyId = null, int? EncryptionKeyVersion = null, string? EncryptionWrappedDekBase64 = null, string? EncryptionRecipientsJson = null);
public sealed record BackupReplicaResult(string StorageProvider, string StorageTarget, string Key, long SizeBytes, string Checksum, string ChecksumAlgorithm, string VerificationState, string VerificationMethod, DateTimeOffset CreatedAt, DateTimeOffset? VerifiedAt, Guid? StorageConnectionId = null);
/// <summary>What the agent reported for one snapshot destination (already validated against the run's snapshot).</summary>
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
    /// <summary>A new run was created.</summary>
    Started,
    /// <summary>The Idempotency-Key was already used for this job: the original run is returned, nothing new was created.</summary>
    Replayed,
    NotFound,
    /// <summary>The job's overlap policy is Skip and another run of the job is queued, retrying or executing. Nothing was created.</summary>
    SkippedOverlap,
    /// <summary>The admission policy refused a new run (<see cref="BackupStartResult.DenialCode"/>). Nothing was created.</summary>
    AdmissionDenied
}
public sealed record BackupStartResult(BackupStartOutcome Outcome, BackupRun? Run, Guid? ActiveRunId = null, string? DenialCode = null);

public enum BackupRetryOutcome
{
    /// <summary>A new attempt was queued on the same run.</summary>
    Started,
    NotFound,
    JobArchived,
    JobDisabled,
    Succeeded,
    Cancelled,
    /// <summary>An attempt is already queued or running.</summary>
    InProgress,
    AttemptsExhausted,
    /// <summary>The job's Skip policy forbids reopening this run while another run of the job is active.</summary>
    OverlapActive
}
public sealed record BackupRetryResult(BackupRetryOutcome Outcome, BackupRun? Run);

/// <summary>A scheduled retry or an automatic network resume that became a Pending attempt; the owning agent can be hinted.</summary>
public sealed record BackupRetryStarted(Guid RunId, AgentId AgentId);

/// <summary>
/// Omitted policies keep the job's current values; the store resolves them under its lock. <paramref name="ApplyUnderLock"/> runs against the job
/// loaded under the same agent lock and inside the same transaction as the update, so schedule, retention and enabled changes commit together with
/// the general fields or not at all: any exception it throws abandons the whole edit.
/// </summary>
public sealed record BackupJobUpdate(string Name, AgentId AgentId, BackupConfiguration Configuration, BackupRetryPolicy? RetryPolicy, BackupOverlapPolicy? OverlapPolicy,
    Action<BackupJob>? ApplyUnderLock = null, Action<BackupJob>? ObserveBeforeUpdate = null);

/// <summary>
/// The run and job operations of the request's tenant. The implementation runs on the filtered tenant context, so a tenant never reaches another's rows.
/// All mutations are atomic and durably committed before returning; their audit rows commit with them. Agent and worker flows are <see cref="IBackupRunPlatformStore"/>.
/// </summary>
public interface IBackupRunStore
{
    /// <summary>
    /// Creates the job. When the job carries an Idempotency-Key that the tenant already used, nothing is created or audited and the EXISTING job is
    /// returned (compare <see cref="BackupJob.Id"/> and <see cref="BackupJob.RequestFingerprint"/> to tell a replay from a conflict). Null when the agent is not usable.
    /// </summary>
    Task<BackupJob?> CreateJobAsync(BackupJob job, CancellationToken cancellationToken, UserId? actor = null);
    Task<BackupJob?> FindJobByIdempotencyKeyAsync(TenantId tenantId, string idempotencyKey, CancellationToken cancellationToken);
    Task<BackupJob?> GetJobAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken);
    Task<BackupJob?> UpdateJobAsync(TenantId tenantId, Guid jobId, BackupJobUpdate update, CancellationToken cancellationToken, UserId? actor = null, DateTimeOffset? now = null);
    /// <summary>Idempotent per (tenant, job, key). Applies the job's overlap policy: Skip refuses, Queue enqueues.</summary>
    Task<BackupStartResult> StartRunAsync(TenantId tenantId, Guid jobId, string idempotencyKey, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
    Task<IReadOnlyList<BackupRun>> ListRunsAsync(TenantId tenantId, Guid? jobId, int limit, CancellationToken cancellationToken);
    Task<BackupRun?> GetRunAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken);
    /// <summary>Cancels Pending and RetryPending runs outright; requests cooperative cancellation of Leased/Running ones.</summary>
    Task<BackupRun?> RequestCancellationAsync(TenantId tenantId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
    /// <summary>Operator retry: a new attempt on the same run, immediately, within the policy's attempt budget. Not related to the manual-start Idempotency-Key.</summary>
    Task<BackupRetryResult> RetryRunAsync(TenantId tenantId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
    Task<BackupMutationResult> SetPauseAsync(TenantId tenantId, Guid runId, bool resume, DateTimeOffset now, CancellationToken cancellationToken, UserId? actor = null);
}

/// <summary>
/// Agent- and worker-driven run flows, unfiltered by tenant (the caller names the tenant from the agent's identity or the row it works on).
/// All mutations are atomic, ownership-filtered and durably committed before returning. Retries and concurrency limits live
/// entirely in the database: a retry is a row (RetryPending + NextAttemptAt) and a slot is a Leased/Running attempt, so neither
/// depends on process memory.
/// </summary>
public interface IBackupRunPlatformStore
{
    /// <summary>The job of a tenant the caller already names (scheduler wake-ups and sweeps); a tenant request reads it through <see cref="IBackupRunStore"/>.</summary>
    Task<BackupJob?> GetJobAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<TransferCheckpoint>> GetCheckpointsAsync(TenantId tenantId, Guid attemptId, CancellationToken cancellationToken);
    Task<TenantId?> FindRunTenantAsync(Guid runId, CancellationToken cancellationToken);
    /// <summary>
    /// Claims the agent's next eligible attempt if the agent, tenant and global limits all have a free slot; null otherwise.
    /// Order is attempt eligibility, run creation, run id.
    /// </summary>
    Task<BackupClaim?> ClaimNextAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<BackupClaim?> GetAttemptAsync(TenantId tenantId, AgentId agentId, Guid attemptId, CancellationToken cancellationToken);
    Task<BackupMutationResult> StartAttemptAsync(BackupLeaseCommand command, CancellationToken cancellationToken);
    Task<BackupQuotaReservationResult> AdjustQuotaReservationAsync(BackupLeaseCommand command, long sizeBytes, CancellationToken cancellationToken);
    Task<BackupQuotaReservationResult> DecideMeasuredSizeAsync(BackupLeaseCommand command, long sizeBytes, CancellationToken cancellationToken);
    Task<BackupLeaseResult?> RenewLeaseAsync(BackupLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<BackupMutationResult> RecordTransferAsync(BackupLeaseCommand command, BackupTransferIntent transfer, CancellationToken cancellationToken);
    Task<BackupMutationResult> ReportProgressAsync(BackupLeaseCommand command, BackupProgress progress, CancellationToken cancellationToken);
    Task<BackupMutationResult> CompleteAttemptAsync(BackupLeaseCommand command, BackupCompletion completion, CancellationToken cancellationToken);
    /// <summary>Marks expired Leased/Running attempts AgentLost and, per policy, schedules their retry or ends the run. Returns the attempts expired.</summary>
    Task<int> ExpireStaleAsync(DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Creates the next attempt of every RetryPending run whose NextAttemptAt has passed. Safe to run from any number of workers or instances.</summary>
    Task<IReadOnlyList<BackupRetryStarted>> StartDueRetriesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    /// <summary>Resumes every PausedByNetworkError run whose backoff has elapsed (see <see cref="BackupRun.ResumeAfterNetworkPause"/>). Safe to run from any number of workers or instances.</summary>
    Task<IReadOnlyList<BackupRetryStarted>> ResumeDueNetworkPausesAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
}
