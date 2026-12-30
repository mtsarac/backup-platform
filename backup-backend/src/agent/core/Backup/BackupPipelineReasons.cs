namespace BackupPlatform.Agent.Core.Backup;

public static class BackupPipelineReasons
{
    public const string EngineNotAvailable = "engine-not-available";
    public const string StorageNotAvailable = "storage-not-available";
    public const string PreCheckError = "pre-check-error";
    public const string ProviderError = "provider-error";
    public const string StagedFileMissing = "staged-file-missing";
    public const string StagedFileChanged = "staged-file-changed";
    public const string SourceHashFailed = "source-hash-failed";
    public const string ArtifactPreparationFailed = "artifact-preparation-failed";
    public const string ArtifactFileMissing = "artifact-file-missing";
    public const string ArtifactHashFailed = "artifact-hash-failed";
    public const string StorageInvalidKey = "storage-invalid-key";
    public const string StorageAlreadyExists = "storage-already-exists";
    public const string StorageIntegrityMismatch = "storage-integrity-mismatch";
    public const string StorageInsufficientSpace = "storage-insufficient-space";
    public const string StorageAccessDenied = "storage-access-denied";
    public const string StorageFolderIsLink = "storage-folder-is-link";
    public const string StorageAuthenticationFailed = "storage-authentication-failed";
    public const string StorageHostKeyMismatch = "storage-host-key-mismatch";
    public const string StorageUnsupportedSecurity = "storage-unsupported-security";
    public const string StorageShareNotFound = "storage-share-not-found";
    public const string StorageFolderNotFound = "storage-folder-not-found";
    public const string StorageTlsNotOffered = "storage-tls-not-offered";
    public const string StorageCertificateUntrusted = "storage-certificate-untrusted";
    public const string StorageCertificateMismatch = "storage-certificate-mismatch";
    public const string StorageTlsSessionReuseRequired = "storage-tls-session-reuse-required";
    public const string StorageNotSupported = "storage-not-supported";
    public const string StorageInvalidConfiguration = "storage-invalid-configuration";
    public const string StorageIoError = "storage-io-error";
    public const string StorageUnexpected = "storage-unexpected";
    public const string ArtifactFileUnreadable = "artifact-file-unreadable";
    public const string ReplicaMissing = "replica-missing";
    public const string ReplicaSizeMismatch = "replica-size-mismatch";
    public const string ReplicaChecksumMismatch = "replica-checksum-mismatch";
    public const string ReplicaInconclusive = "replica-verification-inconclusive";
    public const string ReplicaVerificationError = "replica-verification-error";
    public const string StagingCleanupFailed = "staging-cleanup-failed";
    public const string ReplicaCleanupFailed = "replica-cleanup-failed";
    public const string DestinationTimeout = "destination-timeout";
    public const string UploadPolicyUnavailable = "upload-policy-unavailable";
    public const string QuotaExceeded = "quota-exceeded";
    public const string StorageScopeNotConfigured = "storage-scope-not-configured";
    public const string Cancelled = "cancelled";
    public const string Unexpected = "unexpected";
}
