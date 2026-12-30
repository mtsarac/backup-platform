using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Backup;

internal sealed partial class DatabaseBackupExecution
{
    private StageFailedException Fail(
        BackupExecutionStage stage,
        string reason,
        string message,
        Exception? exception = null,
        BackupFailureKind? kind = null,
        BackupFailureCause cause = BackupFailureCause.Unclassified) =>
        new(Classify(stage, reason, message, exception, kind, cause));

    private BackupFailure Classify(
        BackupExecutionStage stage,
        string reason,
        string message,
        Exception? exception,
        BackupFailureKind? kind = null,
        BackupFailureCause cause = BackupFailureCause.Unclassified)
    {
        var resolved = kind ?? KindOf(stage);
        DatabaseBackupPipeline.LogStageFailed(_logger, exception, stage, resolved, reason);
        return new BackupFailure(resolved, stage, reason, message, cause);
    }

    private static BackupFailureKind KindOf(BackupExecutionStage stage) => stage switch
    {
        BackupExecutionStage.Preparing => BackupFailureKind.PreCheckFailed,
        BackupExecutionStage.BackingUp => BackupFailureKind.SqlBackupFailed,
        BackupExecutionStage.Verifying => BackupFailureKind.VerificationFailed,
        BackupExecutionStage.HashingSource => BackupFailureKind.SourceHashFailed,
        BackupExecutionStage.PreparingArtifact or BackupExecutionStage.HashingArtifact => BackupFailureKind.ArtifactPreparationFailed,
        BackupExecutionStage.Uploading => BackupFailureKind.StorageWriteFailed,
        _ => BackupFailureKind.ReplicaVerificationFailed
    };

    private static BackupFailureCause StorageCause(StorageFailureKind kind) => kind switch
    {
        StorageFailureKind.AccessDenied => BackupFailureCause.PermissionDenied,
        StorageFailureKind.FolderIsLink => BackupFailureCause.FolderIsLink,
        StorageFailureKind.AuthenticationFailed => BackupFailureCause.StorageAuthenticationFailed,
        StorageFailureKind.HostKeyMismatch => BackupFailureCause.StorageHostKeyMismatch,
        StorageFailureKind.UnsupportedSecurity => BackupFailureCause.StorageUnsupportedSecurity,
        StorageFailureKind.ShareNotFound => BackupFailureCause.StorageShareNotFound,
        StorageFailureKind.FolderNotFound => BackupFailureCause.StorageFolderNotFound,
        StorageFailureKind.TlsNotOffered => BackupFailureCause.StorageTlsNotOffered,
        StorageFailureKind.CertificateUntrusted => BackupFailureCause.StorageCertificateUntrusted,
        StorageFailureKind.CertificateMismatch => BackupFailureCause.StorageCertificateMismatch,
        StorageFailureKind.TlsSessionReuseRequired => BackupFailureCause.StorageTlsSessionReuseRequired,
        StorageFailureKind.InvalidConfiguration => BackupFailureCause.InvalidConfiguration,
        StorageFailureKind.NotSupported => BackupFailureCause.Unsupported,
        StorageFailureKind.InsufficientSpace or StorageFailureKind.AlreadyExists or StorageFailureKind.QuotaExceeded => BackupFailureCause.Unclassified,
        StorageFailureKind.NetworkDenied => BackupFailureCause.NetworkDenied,
        StorageFailureKind.ScopeNotConfigured => BackupFailureCause.StorageScopeNotConfigured,
        _ => BackupFailureCause.StorageUnavailable
    };

    private static string StorageReason(StorageFailureKind kind) => kind switch
    {
        StorageFailureKind.AlreadyExists => BackupPipelineReasons.StorageAlreadyExists,
        StorageFailureKind.IntegrityMismatch => BackupPipelineReasons.StorageIntegrityMismatch,
        StorageFailureKind.InsufficientSpace => BackupPipelineReasons.StorageInsufficientSpace,
        StorageFailureKind.QuotaExceeded => BackupPipelineReasons.QuotaExceeded,
        StorageFailureKind.AccessDenied => BackupPipelineReasons.StorageAccessDenied,
        StorageFailureKind.FolderIsLink => BackupPipelineReasons.StorageFolderIsLink,
        StorageFailureKind.AuthenticationFailed => BackupPipelineReasons.StorageAuthenticationFailed,
        StorageFailureKind.HostKeyMismatch => BackupPipelineReasons.StorageHostKeyMismatch,
        StorageFailureKind.UnsupportedSecurity => BackupPipelineReasons.StorageUnsupportedSecurity,
        StorageFailureKind.ShareNotFound => BackupPipelineReasons.StorageShareNotFound,
        StorageFailureKind.FolderNotFound => BackupPipelineReasons.StorageFolderNotFound,
        StorageFailureKind.TlsNotOffered => BackupPipelineReasons.StorageTlsNotOffered,
        StorageFailureKind.CertificateUntrusted => BackupPipelineReasons.StorageCertificateUntrusted,
        StorageFailureKind.CertificateMismatch => BackupPipelineReasons.StorageCertificateMismatch,
        StorageFailureKind.TlsSessionReuseRequired => BackupPipelineReasons.StorageTlsSessionReuseRequired,
        StorageFailureKind.NotSupported => BackupPipelineReasons.StorageNotSupported,
        StorageFailureKind.InvalidConfiguration => BackupPipelineReasons.StorageInvalidConfiguration,
        StorageFailureKind.ScopeNotConfigured => BackupPipelineReasons.StorageScopeNotConfigured,
        StorageFailureKind.Io => BackupPipelineReasons.StorageIoError,
        _ => BackupPipelineReasons.StorageUnexpected
    };
}
