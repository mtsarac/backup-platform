using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL.PreChecks;
using BackupPlatform.BackupProviders.MSSQL.Restore;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal static class SqlServerFailureCauses
{
    public static BackupFailureCause ForPreCheckReason(string reasonCode) => reasonCode switch
    {
        SqlServerPreCheckReasons.ServerUnreachable or SqlServerPreCheckReasons.ConnectionFailed
            or SqlServerPreCheckReasons.MetadataUnavailable => BackupFailureCause.DatabaseUnavailable,
        SqlServerPreCheckReasons.ConnectionTimeout => BackupFailureCause.Timeout,
        SqlServerPreCheckReasons.ConnectionSettingsInvalid => BackupFailureCause.InvalidConfiguration,
        SqlServerPreCheckReasons.ServerCertificateUntrusted => BackupFailureCause.ServerCertificateUntrusted,
        SqlServerPreCheckReasons.AuthenticationFailed => BackupFailureCause.AuthenticationFailed,
        SqlServerPreCheckReasons.DatabaseNotFound => BackupFailureCause.DatabaseNotFound,
        SqlServerPreCheckReasons.PermissionDenied or SqlServerPreCheckReasons.VerifyPermissionDenied => BackupFailureCause.PermissionDenied,
        SqlServerPreCheckReasons.CapabilityUnsupported or SqlServerPreCheckReasons.CapabilityNotRecognized => BackupFailureCause.Unsupported,
        SqlServerPreCheckReasons.StagingPathInvalid or SqlServerPreCheckReasons.StagingPathWrongStyle
            or SqlServerPreCheckReasons.StagingAgentDirectoryMissing or SqlServerPreCheckReasons.StagingAgentNotListable
            or SqlServerPreCheckReasons.StagingAgentNotWritable or SqlServerPreCheckReasons.StagingServerCannotWrite
            or SqlServerPreCheckReasons.StagingServerDirectoryMissing or SqlServerPreCheckReasons.StagingMappingMismatch
            or SqlServerPreCheckReasons.DiskSpaceInsufficient => BackupFailureCause.StagingInvalid,
        _ => BackupFailureCause.Unclassified
    };

    public static BackupFailureCause ForBackupReason(string reasonCode) => reasonCode switch
    {
        SqlServerBackupReasons.ServerUnavailable or SqlServerBackupReasons.ConnectionLost => BackupFailureCause.DatabaseUnavailable,
        SqlServerBackupReasons.BackupTimeout or SqlServerBackupReasons.VerifyTimeout => BackupFailureCause.Timeout,
        SqlServerBackupReasons.ServerCertificateUntrusted => BackupFailureCause.ServerCertificateUntrusted,
        SqlServerBackupReasons.AuthenticationFailed => BackupFailureCause.AuthenticationFailed,
        SqlServerBackupReasons.PermissionDenied or SqlServerBackupReasons.VerifyPermissionDenied => BackupFailureCause.PermissionDenied,
        SqlServerBackupReasons.DatabaseNotFound => BackupFailureCause.DatabaseNotFound,
        SqlServerBackupReasons.BackupNotSupported or SqlServerBackupReasons.RequiredOptionUnsupported => BackupFailureCause.Unsupported,
        SqlServerBackupReasons.StagingAgentDirectoryMissing or SqlServerBackupReasons.StagingMappingMismatch
            or SqlServerBackupReasons.StagingWriteFailed or SqlServerBackupReasons.StagedFileExists => BackupFailureCause.StagingInvalid,
        _ => BackupFailureCause.Unclassified
    };

    public static BackupFailureCause ForRestoreReason(string reasonCode) => reasonCode switch
    {
        SqlServerPreCheckReasons.ServerUnreachable or SqlServerPreCheckReasons.ConnectionFailed or SqlServerPreCheckReasons.MetadataUnavailable
            or SqlServerRestoreReasons.ServerUnavailable or SqlServerRestoreReasons.ConnectionLost => BackupFailureCause.DatabaseUnavailable,
        SqlServerRestoreReasons.ConnectionTimeout or SqlServerRestoreReasons.InspectTimeout or SqlServerRestoreReasons.RestoreTimeout
            or SqlServerRestoreReasons.VerifyTimeout => BackupFailureCause.Timeout,
        SqlServerRestoreReasons.ConnectionSettingsInvalid or SqlServerRestoreReasons.DatabaseNameInvalid => BackupFailureCause.InvalidConfiguration,
        SqlServerRestoreReasons.ServerCertificateUntrusted => BackupFailureCause.ServerCertificateUntrusted,
        SqlServerRestoreReasons.AuthenticationFailed => BackupFailureCause.AuthenticationFailed,
        SqlServerRestoreReasons.PermissionDenied or SqlServerRestoreReasons.RestorePermissionDenied => BackupFailureCause.PermissionDenied,
        RestoreReasonCodes.TargetDatabaseMissing => BackupFailureCause.DatabaseNotFound,
        RestoreReasonCodes.BackupTypeUnsupported or RestoreReasonCodes.TargetVersionTooOld or SqlServerRestoreReasons.BackupEncryptedUnsupported
            or SqlServerRestoreReasons.BackupEncryptionKeyMissing => BackupFailureCause.Unsupported,
        SqlServerRestoreReasons.BackupFileUnreadable => BackupFailureCause.StagingInvalid,
        _ => BackupFailureCause.Unclassified
    };
}
