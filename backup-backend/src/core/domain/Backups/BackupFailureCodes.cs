namespace BackupPlatform.Domain.Backups;

public static class BackupFailureCodes
{
    public const string PreCheckFailed = "PreCheckFailed";
    public const string SqlBackupFailed = "SqlBackupFailed";
    public const string VerificationFailed = "VerificationFailed";
    public const string HashFailed = "HashFailed";
    public const string StorageWriteFailed = "StorageWriteFailed";
    public const string ReplicaVerificationFailed = "ReplicaVerificationFailed";
    public const string InternalError = "InternalError";

    public const string DatabaseUnavailable = "DatabaseUnavailable";
    public const string OperationTimedOut = "OperationTimedOut";
    public const string StorageUnavailable = "StorageUnavailable";
    public const string DatabaseNotFound = "DatabaseNotFound";
    public const string InvalidConfiguration = "InvalidConfiguration";
    public const string UnsupportedCapability = "UnsupportedCapability";
    public const string AuthenticationFailed = "AuthenticationFailed";
    public const string PermissionDenied = "PermissionDenied";
    public const string FolderIsLink = "FolderIsLink";
    public const string StagingInvalid = "StagingInvalid";
    public const string SnapshotFailed = "SnapshotFailed";
    public const string QuotaExceeded = "QuotaExceeded";
    public const string StorageInsufficientSpace = "StorageInsufficientSpace";
    public const string StorageAuthenticationFailed = "StorageAuthenticationFailed";
    public const string StorageHostKeyMismatch = "StorageHostKeyMismatch";
    public const string StorageUnsupportedSecurity = "StorageUnsupportedSecurity";
    public const string StorageShareNotFound = "StorageShareNotFound";
    public const string StorageFolderNotFound = "StorageFolderNotFound";
    public const string StorageTlsNotOffered = "StorageTlsNotOffered";
    public const string StorageCertificateUntrusted = "StorageCertificateUntrusted";
    public const string StorageCertificateMismatch = "StorageCertificateMismatch";
    public const string StorageTlsSessionReuseRequired = "StorageTlsSessionReuseRequired";
    public const string EncryptionRequired = "EncryptionRequired";
    public const string ServerCertificateUntrusted = "ServerCertificateUntrusted";
    public const string ServerTlsUnavailable = "ServerTlsUnavailable";
    public const string NetworkDenied = "NetworkDenied";
    public const string StorageScopeNotConfigured = "StorageScopeNotConfigured";
    public const string FileAccessDenied = "FileAccessDenied";
    public const string FileLocked = "FileLocked";
    public const string FileBackupFailed = "FileBackupFailed";
    public const string StagingDiskFull = "StagingDiskFull";

    public const string AgentNotConfigured = "AgentNotConfigured";
    public const string ResultRefused = "ResultRefused";
    public const string ResultNotAccepted = "ResultNotAccepted";
    public const string ServerOutdated = "ServerOutdated";

    public const string Cancelled = "Cancelled";
    public const string AgentLost = "AgentLost";
    public const string ScheduleGraceExpired = "ScheduleGraceExpired";
    public const string ChainAnchorMissing = "ChainAnchorMissing";
    public const string ChainBroken = "ChainBroken";

    private static readonly Dictionary<string, bool> AgentReported = new(StringComparer.Ordinal)
    {
        [PreCheckFailed] = false,
        [SqlBackupFailed] = false,
        [VerificationFailed] = false,
        [HashFailed] = false,
        [StorageWriteFailed] = false,
        [ReplicaVerificationFailed] = true,
        [InternalError] = false,
        [DatabaseUnavailable] = true,
        [OperationTimedOut] = true,
        [StorageUnavailable] = true,
        [DatabaseNotFound] = false,
        [InvalidConfiguration] = false,
        [UnsupportedCapability] = false,
        [AuthenticationFailed] = false,
        [PermissionDenied] = false,
        [FolderIsLink] = false,
        [QuotaExceeded] = false,
        [StorageInsufficientSpace] = false,
        [StorageAuthenticationFailed] = false,
        [StorageHostKeyMismatch] = false,
        [StorageUnsupportedSecurity] = false,
        [StorageShareNotFound] = false,
        [StorageFolderNotFound] = false,
        [StorageTlsNotOffered] = false,
        [StorageCertificateUntrusted] = false,
        [StorageCertificateMismatch] = false,
        [StorageTlsSessionReuseRequired] = false,
        [EncryptionRequired] = false,
        [ServerCertificateUntrusted] = false,
        [ServerTlsUnavailable] = false,
        [NetworkDenied] = false,
        [AgentNotConfigured] = false,
        [StorageScopeNotConfigured] = false,
        [StagingInvalid] = false,
        [SnapshotFailed] = true,
        [ResultRefused] = false,
        [ResultNotAccepted] = false,
        [FileAccessDenied] = false,
        [FileLocked] = false,
        [FileBackupFailed] = false,
        [StagingDiskFull] = false
    };

    public static IReadOnlyCollection<string> AgentReportable => AgentReported.Keys;

    public static bool IsAgentReportable(string? code) => code is not null && AgentReported.ContainsKey(code);

    public static bool IsPlatformGenerated(string? code) => code is ChainAnchorMissing or ChainBroken or ServerOutdated;

    public static bool IsKnown(string? code) => IsAgentReportable(code) || IsPlatformGenerated(code) || code is Cancelled or AgentLost or ScheduleGraceExpired;

    public static bool IsRetryable(string? code) => code switch
    {
        null => false,
        AgentLost => true,
        _ => AgentReported.TryGetValue(code, out var retryable) && retryable
    };
}

public enum BackupOverlapPolicy
{
    Skip = 1,
    Queue = 2
}

public enum BackupRetryState
{
    None = 0,
    Scheduled = 1,
    Exhausted = 2,
    NotRetryable = 3
}
