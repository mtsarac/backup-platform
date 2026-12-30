using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Restore;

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
            RestoreFailureKind.FileRestoreFailed => RestoreAgentFailureCodes.FileRestoreFailed,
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
        RestoreReasonCodes.FileTargetNotWritable => RestoreAgentFailureCodes.FileTargetNotWritable,
        RestoreReasonCodes.FileLocked => RestoreAgentFailureCodes.FileLocked,
        RestoreReasonCodes.FileDiskFull => RestoreAgentFailureCodes.FileDiskFull,
        RestoreReasonCodes.FileTargetExists => RestoreAgentFailureCodes.FileTargetExists,
        RestoreReasonCodes.FileRestoreFailed => RestoreAgentFailureCodes.FileRestoreFailed,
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
        BackupFailureCause.StorageUnsupportedSecurity => RestoreAgentFailureCodes.StorageUnsupportedSecurity,
        BackupFailureCause.StorageShareNotFound => RestoreAgentFailureCodes.StorageShareNotFound,
        BackupFailureCause.StorageFolderNotFound => RestoreAgentFailureCodes.StorageFolderNotFound,
        BackupFailureCause.StorageTlsNotOffered => RestoreAgentFailureCodes.StorageTlsNotOffered,
        BackupFailureCause.StorageCertificateUntrusted => RestoreAgentFailureCodes.StorageCertificateUntrusted,
        BackupFailureCause.StorageCertificateMismatch => RestoreAgentFailureCodes.StorageCertificateMismatch,
        BackupFailureCause.StorageTlsSessionReuseRequired => RestoreAgentFailureCodes.StorageTlsSessionReuseRequired,
        BackupFailureCause.ServerTlsUnavailable => RestoreAgentFailureCodes.ServerTlsUnavailable,
        BackupFailureCause.NetworkDenied => RestoreAgentFailureCodes.NetworkDenied,
        _ => null
    };

    public static string FromStorage(StorageFailureKind kind) => kind switch
    {
        StorageFailureKind.NotFound => RestoreAgentFailureCodes.ReplicaUnavailable,
        StorageFailureKind.InsufficientSpace => RestoreAgentFailureCodes.InsufficientDiskSpace,
        StorageFailureKind.IntegrityMismatch => RestoreAgentFailureCodes.ChecksumMismatch,
        StorageFailureKind.NotSupported => RestoreAgentFailureCodes.UnsupportedCapability,
        StorageFailureKind.InvalidConfiguration => RestoreAgentFailureCodes.InvalidConfiguration,
        StorageFailureKind.ScopeNotConfigured => RestoreAgentFailureCodes.InvalidConfiguration,
        StorageFailureKind.AuthenticationFailed => RestoreAgentFailureCodes.StorageAuthenticationFailed,
        StorageFailureKind.HostKeyMismatch => RestoreAgentFailureCodes.StorageHostKeyMismatch,
        StorageFailureKind.UnsupportedSecurity => RestoreAgentFailureCodes.StorageUnsupportedSecurity,
        StorageFailureKind.ShareNotFound => RestoreAgentFailureCodes.StorageShareNotFound,
        StorageFailureKind.FolderNotFound => RestoreAgentFailureCodes.StorageFolderNotFound,
        StorageFailureKind.TlsNotOffered => RestoreAgentFailureCodes.StorageTlsNotOffered,
        StorageFailureKind.CertificateUntrusted => RestoreAgentFailureCodes.StorageCertificateUntrusted,
        StorageFailureKind.CertificateMismatch => RestoreAgentFailureCodes.StorageCertificateMismatch,
        StorageFailureKind.TlsSessionReuseRequired => RestoreAgentFailureCodes.StorageTlsSessionReuseRequired,
        StorageFailureKind.NetworkDenied => RestoreAgentFailureCodes.NetworkDenied,
        _ => RestoreAgentFailureCodes.StorageUnavailable
    };
}
