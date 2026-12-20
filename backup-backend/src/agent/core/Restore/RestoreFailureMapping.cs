using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Restore;

public static class RestoreAgentFailureCodes
{
    public const string ReplicaUnavailable = "ReplicaUnavailable";
    public const string ArtifactTransferFailed = "ArtifactTransferFailed";
    public const string ArtifactKeyUnavailable = "ArtifactKeyUnavailable";
    public const string ChecksumMismatch = "ChecksumMismatch";
    public const string StorageUnavailable = "StorageUnavailable";
    public const string StorageHostKeyMismatch = "StorageHostKeyMismatch";
    public const string BackupInvalid = "BackupInvalid";
    public const string BackupTypeUnsupported = "BackupTypeUnsupported";
    public const string IncompatibleVersion = "IncompatibleVersion";
    public const string FileMappingFailed = "FileMappingFailed";
    public const string PreCheckFailed = "PreCheckFailed";
    public const string TargetDatabaseExists = "TargetDatabaseExists";
    public const string TargetDatabaseNotFound = "TargetDatabaseNotFound";
    public const string TargetInUse = "TargetInUse";
    public const string TargetProtected = "TargetProtected";
    public const string InsufficientDiskSpace = "InsufficientDiskSpace";
    public const string SqlRestoreFailed = "SqlRestoreFailed";
    public const string DatabaseUnavailable = "DatabaseUnavailable";
    public const string OperationTimedOut = "OperationTimedOut";
    public const string AuthenticationFailed = "AuthenticationFailed";
    public const string PermissionDenied = "PermissionDenied";
    public const string InvalidConfiguration = "InvalidConfiguration";
    public const string UnsupportedCapability = "UnsupportedCapability";
    public const string StagingInvalid = "StagingInvalid";
    public const string AgentNotConfigured = "AgentNotConfigured";
    public const string InternalError = "InternalError";
    public const string VerificationFailed = "VerificationFailed";
    public const string ServerCertificateUntrusted = "ServerCertificateUntrusted";
    public const string ProtocolVersionUnsupported = "ProtocolVersionUnsupported";
    public const string UnsupportedLayout = "UnsupportedLayout";

    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> Reportable { get; } =
    [
        ReplicaUnavailable, ArtifactTransferFailed, ArtifactKeyUnavailable, ChecksumMismatch, StorageUnavailable, StorageHostKeyMismatch,
        BackupInvalid, BackupTypeUnsupported, IncompatibleVersion, FileMappingFailed,
        PreCheckFailed, TargetDatabaseExists, TargetDatabaseNotFound, TargetInUse, TargetProtected, InsufficientDiskSpace,
        SqlRestoreFailed, DatabaseUnavailable, OperationTimedOut, AuthenticationFailed, PermissionDenied,
        InvalidConfiguration, UnsupportedCapability, StagingInvalid, InternalError, VerificationFailed, ServerCertificateUntrusted, AgentNotConfigured,
        ProtocolVersionUnsupported, UnsupportedLayout
    ];
}

public static class RestorePipelineReasons
{
    public const string EngineNotAvailable = "engine-not-available";
    public const string StorageNotAvailable = "storage-not-available";
    public const string StorageNotReadable = "storage-not-readable";
    public const string InvalidReplicaKey = "invalid-replica-key";
    public const string ReplicaTenantMismatch = "replica-tenant-mismatch";
    public const string ReplicaMissing = "replica-missing";
    public const string ReplicaSizeMismatch = "replica-size-mismatch";
    public const string ReplicaChecksumMismatch = "replica-checksum-mismatch";
    public const string ReplicaReadFailed = "replica-read-failed";
    public const string StagingMissing = "staging-missing";
    public const string StagingNotWritable = "staging-not-writable";
    public const string StagingInsufficientSpace = "staging-insufficient-space";
    public const string StagingSpaceUnknown = "staging-space-unknown";
    public const string StagingWriteFailed = "staging-write-failed";
    public const string StagedFileMissing = "staged-file-missing";
    public const string PreCheckError = "pre-check-error";
    public const string InspectionError = "inspection-error";
    public const string PlanError = "plan-error";
    public const string ProviderError = "provider-error";
    public const string StagingCleanupFailed = "staging-cleanup-failed";
    public const string ChecksumNotVerified = "checksum-not-verified";
    public const string ArtifactKeyUnavailable = "artifact-key-unavailable";
    public const string ArtifactAuthenticationFailed = "artifact-authentication-failed";
    public const string SourceChecksumMismatch = "source-checksum-mismatch";
    public const string Cancelled = "cancelled";
    public const string Unexpected = "unexpected";
    public const string VerificationUnsupported = "verification-unsupported";
    public const string VerificationError = "verification-error";
    public const string VerificationFailed = "verification-failed";
    public const string CleanupFailed = "cleanup-failed";
    public const string Timeout = "timeout";
    public const string BackupTypeUnsupported = "backup-type-unsupported";
    public const string ProtocolVersionUnsupported = "protocol-version-unsupported";
    public const string UnsupportedLayout = "unsupported-layout";

    public static class Checks
    {
        public const string SourceKey = "source.key";
        public const string SourceStorage = "source.storage";
        public const string SourceReplica = "source.replica";
    }
}

internal static class RestoreFailureMapping
{
    public static string Map(string reasonCode, BackupFailureCause cause, RestoreFailureKind? kind)
    {
        if (FromReason(reasonCode) is { } byReason)
        {
            return byReason;
        }

        if (FromCause(cause) is { } byCause)
        {
            return byCause;
        }

        return kind switch
        {
            RestoreFailureKind.PreCheckFailed => RestoreAgentFailureCodes.PreCheckFailed,
            RestoreFailureKind.BackupInvalid => RestoreAgentFailureCodes.BackupInvalid,
            RestoreFailureKind.SqlRestoreFailed => RestoreAgentFailureCodes.SqlRestoreFailed,
            _ => RestoreAgentFailureCodes.InternalError
        };
    }

    public static string? FromReason(string reasonCode) => reasonCode switch
    {
        RestoreReasonCodes.TargetDatabaseExists => RestoreAgentFailureCodes.TargetDatabaseExists,
        RestoreReasonCodes.TargetDatabaseMissing => RestoreAgentFailureCodes.TargetDatabaseNotFound,
        RestoreReasonCodes.TargetInUse => RestoreAgentFailureCodes.TargetInUse,
        RestoreReasonCodes.TargetProtected => RestoreAgentFailureCodes.TargetProtected,
        RestoreReasonCodes.BackupTypeUnsupported => RestoreAgentFailureCodes.BackupTypeUnsupported,
        RestoreReasonCodes.TargetVersionTooOld => RestoreAgentFailureCodes.IncompatibleVersion,
        RestoreReasonCodes.InsufficientDiskSpace => RestoreAgentFailureCodes.InsufficientDiskSpace,
        RestoreReasonCodes.FileMappingFailed => RestoreAgentFailureCodes.FileMappingFailed,
        _ => null
    };

    public static string? FromCause(BackupFailureCause cause) => cause switch
    {
        BackupFailureCause.DatabaseUnavailable => RestoreAgentFailureCodes.DatabaseUnavailable,
        BackupFailureCause.Timeout => RestoreAgentFailureCodes.OperationTimedOut,
        BackupFailureCause.DatabaseNotFound => RestoreAgentFailureCodes.TargetDatabaseNotFound,
        BackupFailureCause.InvalidConfiguration => RestoreAgentFailureCodes.InvalidConfiguration,
        BackupFailureCause.Unsupported => RestoreAgentFailureCodes.UnsupportedCapability,
        BackupFailureCause.AuthenticationFailed => RestoreAgentFailureCodes.AuthenticationFailed,
        BackupFailureCause.PermissionDenied => RestoreAgentFailureCodes.PermissionDenied,
        BackupFailureCause.ServerCertificateUntrusted => RestoreAgentFailureCodes.ServerCertificateUntrusted,
        BackupFailureCause.StagingInvalid => RestoreAgentFailureCodes.StagingInvalid,
        BackupFailureCause.AgentNotConfigured => RestoreAgentFailureCodes.AgentNotConfigured,
        BackupFailureCause.StorageUnavailable => RestoreAgentFailureCodes.StorageUnavailable,
        BackupFailureCause.StorageHostKeyMismatch => RestoreAgentFailureCodes.StorageHostKeyMismatch,
        _ => null
    };

    public static string FromStorage(StorageFailureKind kind) => kind switch
    {
        StorageFailureKind.NotFound => RestoreAgentFailureCodes.ReplicaUnavailable,
        StorageFailureKind.InsufficientSpace => RestoreAgentFailureCodes.InsufficientDiskSpace,
        StorageFailureKind.IntegrityMismatch => RestoreAgentFailureCodes.ChecksumMismatch,
        StorageFailureKind.NotSupported => RestoreAgentFailureCodes.UnsupportedCapability,
        StorageFailureKind.InvalidConfiguration => RestoreAgentFailureCodes.InvalidConfiguration,
        StorageFailureKind.HostKeyMismatch => RestoreAgentFailureCodes.StorageHostKeyMismatch,
        _ => RestoreAgentFailureCodes.StorageUnavailable
    };
}
