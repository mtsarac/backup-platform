namespace BackupPlatform.Contracts.Restores;

public static class RestoreAgentFailureCodes
{
    public const string ReplicaUnavailable = "ReplicaUnavailable";
    public const string ResultRefused = "ResultRefused";
    public const string ResultNotAccepted = "ResultNotAccepted";
    public const string ArtifactTransferFailed = "ArtifactTransferFailed";
    public const string ArtifactKeyUnavailable = "ArtifactKeyUnavailable";
    public const string ChecksumMismatch = "ChecksumMismatch";
    public const string StorageUnavailable = "StorageUnavailable";
    public const string StorageAuthenticationFailed = "StorageAuthenticationFailed";
    public const string StorageHostKeyMismatch = "StorageHostKeyMismatch";
    public const string StorageUnsupportedSecurity = "StorageUnsupportedSecurity";
    public const string StorageShareNotFound = "StorageShareNotFound";
    public const string StorageFolderNotFound = "StorageFolderNotFound";
    public const string StorageTlsNotOffered = "StorageTlsNotOffered";
    public const string StorageCertificateUntrusted = "StorageCertificateUntrusted";
    public const string StorageCertificateMismatch = "StorageCertificateMismatch";
    public const string StorageTlsSessionReuseRequired = "StorageTlsSessionReuseRequired";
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
    public const string ServerTlsUnavailable = "ServerTlsUnavailable";
    public const string NetworkDenied = "NetworkDenied";
    public const string FileTargetNotWritable = "FileTargetNotWritable";
    public const string FileLocked = "FileLocked";
    public const string FileDiskFull = "FileDiskFull";
    public const string FileTargetExists = "FileTargetExists";
    public const string FileRestoreFailed = "FileRestoreFailed";

    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> Reportable { get; } =
    [
        ReplicaUnavailable, ArtifactTransferFailed, ArtifactKeyUnavailable, ChecksumMismatch, StorageUnavailable, StorageAuthenticationFailed, StorageHostKeyMismatch, StorageUnsupportedSecurity, StorageShareNotFound,
        StorageFolderNotFound, StorageTlsNotOffered, StorageCertificateUntrusted, StorageCertificateMismatch, StorageTlsSessionReuseRequired,
        BackupInvalid, BackupTypeUnsupported, IncompatibleVersion, FileMappingFailed,
        PreCheckFailed, TargetDatabaseExists, TargetDatabaseNotFound, TargetInUse, TargetProtected, InsufficientDiskSpace,
        SqlRestoreFailed, DatabaseUnavailable, OperationTimedOut, AuthenticationFailed, PermissionDenied,
        InvalidConfiguration, UnsupportedCapability, StagingInvalid, InternalError, VerificationFailed, ServerCertificateUntrusted, AgentNotConfigured,
        ProtocolVersionUnsupported, UnsupportedLayout, ServerTlsUnavailable, ResultRefused, ResultNotAccepted, NetworkDenied,
        FileTargetNotWritable, FileLocked, FileDiskFull, FileTargetExists, FileRestoreFailed
    ];
}
