using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Lists;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Application.Restores;

public static class RestoreAgentCapability
{
    public const string Identifier = "mssql.restore.database";
    public const string PrecheckIdentifier = "mssql.restore.precheck";
    public const string DiscoveryIdentifier = "mssql.restore.discovery";

    public static string ForPurpose(RestorePurpose purpose, string engine = DatabaseEngines.MsSql) => (engine, purpose) switch
    {
        (DatabaseEngines.MsSql, RestorePurpose.Execution) => Identifier,
        (DatabaseEngines.MsSql, RestorePurpose.Precheck) => PrecheckIdentifier,
        (DatabaseEngines.MsSql, RestorePurpose.Discovery) => DiscoveryIdentifier,
        (DatabaseEngines.PostgreSql, RestorePurpose.Execution) => "postgres.restore.full",
        (DatabaseEngines.PostgreSql, RestorePurpose.Precheck) => "postgres.restore.precheck",
        (DatabaseEngines.PostgreSql, RestorePurpose.Discovery) => "postgres.restore.discovery",
        ("mssql", RestorePurpose.Verification) => RestoreTaskTypes.MssqlVerificationCapability,
        (DatabaseEngines.PostgreSql, RestorePurpose.Verification) => RestoreTaskTypes.PostgresVerificationCapability,
        (DatabaseEngines.FileSystem, RestorePurpose.Execution) => "file-system.restore.full",
        (DatabaseEngines.FileSystem, RestorePurpose.Precheck) => "file-system.restore.precheck",
        (DatabaseEngines.FileSystem, RestorePurpose.Discovery) => "file-system.restore.discovery",
        (DatabaseEngines.FileSystem, RestorePurpose.Verification) => "file-system.restore.verification",
        _ => throw new ArgumentException("Unknown restore engine or purpose.")
    };
}

public sealed record RestoreCommand(TenantId TenantId, Guid ArtifactId, Guid? ReplicaId, AgentId AgentId, RestoreTarget Target, string DatabaseName,
    RestoreMode Mode, bool OverwriteConfirmed, RestoreOptions Options, string IdempotencyKey, string RequestFingerprint, Guid? RequestedByUserId, DateTimeOffset Now,
    RestorePurpose Purpose = RestorePurpose.Execution, Guid? PrecheckId = null, DateTimeOffset? RequestedTargetTime = null);

public enum RestoreCreateOutcome
{
    Created,
    Replayed,
    ArtifactNotFound,
    AgentNotFound,
    AgentNotActive,
    AgentCannotRestore,
    SourceRejected,
    IdempotencyConflict,
    PrecheckRejected,
}

public sealed record RestoreCreateResult(RestoreCreateOutcome Outcome, RestoreOperation? Operation = null, RestoreSourceRejection? Rejection = null);

public sealed record RestorePartReplica(int Ordinal, BackupReplica Replica, RestoreSourceAccess Access, string Format, string SourceChecksum,
    DateTimeOffset? LogEndsAt = null, int? SourceUtcOffsetMinutes = null);

public sealed record RestoreClaim(RestoreOperation Operation, RestoreAttempt Attempt, BackupReplica Replica, string Engine = DatabaseEngines.MsSql, string ArtifactFormat = BackupArtifact.PlainFormat, string SourceChecksum = "",
    IReadOnlyList<RestorePartReplica>? PartReplicas = null, IReadOnlyList<string>? SourcePaths = null);

public sealed record RestoreLeaseCommand(TenantId TenantId, AgentId AgentId, Guid AttemptId, Guid LeaseToken, DateTimeOffset Now)
{
    public string? SoftwareVersion { get; init; }
    public string? ProtocolVersion { get; init; }
    public string? Platform { get; init; }
}

public sealed record RestoreProgress(string Stage, double? Percent);

public sealed record RestoreLeaseOutcome(BackupMutationResult Result, DateTimeOffset? LeaseExpiresAt = null, bool CancellationRequested = false);

public sealed record RestoreQuery(ListQuery List, RestoreStatus? Status = null, Guid? ArtifactId = null, Guid? AgentId = null, RestorePurpose? Purpose = RestorePurpose.Execution);

public sealed record RestoreCleanupClaim(RestoreOperation Operation, Guid LeaseToken, string Engine);

public enum RestoreCleanupRequestOutcome
{
    Accepted,
    NotFound,
    NotApplicable,
    ConfirmationMismatch,
    RetentionNotElapsed
}

public sealed record RestoreCleanupRequestResult(RestoreCleanupRequestOutcome Outcome, RestoreOperation? Operation = null, DateTimeOffset? RetainedUntil = null);

public sealed record RestorePage(IReadOnlyList<RestoreOperation> Items, long TotalCount, int Page, int PageSize);

public sealed record RestoreChainCommand(TenantId TenantId, Guid JobId, Guid PrecheckId, AgentId AgentId, RestoreTarget Target, string DatabaseName,
    RestoreMode Mode, bool OverwriteConfirmed, RestoreOptions Options, string IdempotencyKey, string RequestFingerprint, Guid? RequestedByUserId, DateTimeOffset Now);

public enum RestoreChainCreateOutcome
{
    Created,
    Replayed,
    JobNotFound,
    PrecheckRejected,
    PlanChanged,
    AgentNotFound,
    AgentNotActive,
    AgentCannotRestore,
    SourceRejected,
    IdempotencyConflict,
}

public sealed record RestoreChainCreateResult(RestoreChainCreateOutcome Outcome, RestoreOperation? Operation = null, RestoreSourceRejection? Rejection = null,
    RestorePlanPrecheckView? FreshPrecheck = null);

public interface IRestoreStore
{
    Task<RestoreCreateResult> CreateAsync(RestoreCommand command, CancellationToken cancellationToken);
    Task<RestoreChainCreateResult> CreateChainAsync(RestoreChainCommand command, CancellationToken cancellationToken);
    Task<RestoreOperation?> GetAsync(TenantId tenantId, Guid restoreId, CancellationToken cancellationToken);
    Task<RestorePage> ListAsync(TenantId tenantId, RestoreQuery query, CancellationToken cancellationToken);
    Task<RestoreOperation?> RequestCancellationAsync(TenantId tenantId, Guid restoreId, DateTimeOffset now, CancellationToken cancellationToken, Guid? requestedByUserId = null);
    Task<RestoreCleanupRequestResult> RequestCleanupAsync(TenantId tenantId, Guid restoreId, DateTimeOffset now, TimeSpan rollbackRetention, Guid? requestedByUserId,
        CancellationToken cancellationToken);
}

public interface IRestorePlatformStore
{
    Task<RestoreOperation?> GetAsync(TenantId tenantId, Guid restoreId, CancellationToken cancellationToken);
    Task<RestoreClaim?> ClaimNextAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, TimeSpan unclaimedExpiry, CancellationToken cancellationToken);
    Task<RestoreLeaseOutcome> StartAsync(RestoreLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<RestoreLeaseOutcome> RenewLeaseAsync(RestoreLeaseCommand command, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<BackupMutationResult> ReportProgressAsync(RestoreLeaseCommand command, RestoreProgress progress, CancellationToken cancellationToken);
    Task<BackupMutationResult> CompleteAsync(RestoreLeaseCommand command, RestoreCompletion completion, CancellationToken cancellationToken);
    Task<RestoreCleanupClaim?> ClaimCleanupAsync(TenantId tenantId, AgentId agentId, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<BackupMutationResult> CompleteCleanupAsync(TenantId tenantId, AgentId agentId, Guid operationId, Guid leaseToken, bool removed, string? failureCode, DateTimeOffset now,
        CancellationToken cancellationToken);
    Task<int> ExpireStaleAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> ExpireUnclaimedAsync(DateTimeOffset now, TimeSpan maximumWait, CancellationToken cancellationToken);
}
