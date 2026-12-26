namespace BackupPlatform.Contracts.Backups;

public static class TaskStorageProtocol
{
    public const string DirectCapability = "storage.agent-direct";
    public const string LeaseHeader = "X-Task-Lease";
    public const string KeyHeader = "X-Storage-Key";
    public const string ProviderStateHeader = "X-Storage-Provider-State";
    public const string ChecksumHeader = "X-Storage-Sha256";
    public const string DestinationHeader = "X-Storage-Destination";
    public const string RestoreHeader = "X-Restore-Operation";
    public const string ArtifactHeader = "X-Restore-Artifact";
}

public sealed record TaskStorageResponse
{
    public bool Exists { get; init; }
    public long SizeBytes { get; init; }
    public string? Checksum { get; init; }
    public DateTimeOffset LastModifiedUtc { get; init; }
    public string? VerificationStatus { get; init; }
    public string? VerificationMethod { get; init; }
    public string? FailureKind { get; init; }
    public bool ObjectMayRemain { get; init; }
    public string? RemainingObjectKey { get; init; }
}

public sealed record TaskStorageVerifyRequest(long SizeBytes, string Checksum);

public sealed record CentralUploadResponse(string Key, long SizeBytes, string Checksum);

public sealed record CentralUploadStatusResponse(string Key, long OffsetBytes, bool Published = false, long? SizeBytes = null, string? Checksum = null);

public static class CentralUploadErrors
{
    public const string QuotaExceeded = "quota_exceeded";
    public const string InsufficientSpace = "insufficient_space";
    public const string IntegrityMismatch = "integrity_mismatch";
    public const string UploadInProgress = "upload_in_progress";
    public const string Unavailable = "storage_unavailable";
    public const string Incomplete = "upload_incomplete";
    public const string OffsetMismatch = "offset_mismatch";
    public const string UnusableName = "unusable_storage_name";
    public const string ScopeNotConfigured = "storage_scope_not_configured";
}

public sealed record TaskStorageAccessResponse
{
    public required string ProviderType { get; init; }
    public string? AccessToken { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public string? FolderId { get; init; }
    public string? Host { get; init; }
    public int Port { get; init; } = 22;
    public string? Username { get; init; }
    public string? AuthenticationType { get; init; }
    public string? RemoteBaseDirectory { get; init; }
    public string? Path { get; init; }
    public string? HostKeyFingerprint { get; init; }
    public string? Password { get; init; }
    public string? PrivateKey { get; init; }
    public string? Passphrase { get; init; }
    public IReadOnlyDictionary<string, string>? Configuration { get; init; }
    public string? GetUrl { get; init; }
    public string? HeadUrl { get; init; }
    public string? DeleteUrl { get; init; }
    public string? Domain { get; init; }

    public override string ToString() =>
        $"TaskStorageAccessResponse {{ ProviderType = {ProviderType}, Credentials = [REDACTED] }}";
}

public sealed record TaskStorageCatalogRecord(
    string FileId,
    string ParentFolderId,
    string FileName,
    long SizeBytes,
    string? Checksum,
    string? Md5Checksum);

public sealed record TaskStorageCatalogSaveRequest(
    string StorageKey,
    TaskStorageCatalogRecord Record);
public sealed record TaskStorageMultipartStartResponse(
    string UploadId,
    string Key,
    long PartSizeBytes,
    int PartCount,
    DateTimeOffset ExpiresAt,
    bool Completed = false,
    long SizeBytes = 0,
    string? ETag = null,
    DateTimeOffset LastModifiedUtc = default);

public sealed record TaskStoragePartDigest(int PartNumber, string ContentMd5Base64);

public sealed record TaskStoragePartGrantRequest(
    string UploadId,
    IReadOnlyList<int> PartNumbers,
    IReadOnlyList<TaskStoragePartDigest>? PartDigests = null);

public sealed record TaskStoragePartGrant(
    int PartNumber,
    string Url,
    DateTimeOffset ExpiresAt);

public sealed record TaskStoragePartGrantResponse(
    IReadOnlyList<TaskStoragePartGrant> Parts);

public sealed record TaskStorageCompletedPart(
    int PartNumber,
    string ETag);

public sealed record TaskStorageMultipartCompleteRequest(
    string UploadId,
    IReadOnlyList<TaskStorageCompletedPart> Parts);

public sealed record TaskStorageMultipartCompleteResponse(
    string Key,
    long SizeBytes,
    string ETag,
    DateTimeOffset LastModifiedUtc);

public sealed record TaskStorageMultipartAbortRequest(string UploadId);

public sealed record TaskStorageObjectHeadResponse(
    bool Exists,
    long SizeBytes,
    string? ETag,
    DateTimeOffset LastModifiedUtc);
public sealed record TaskStorageObjectReadGrantResponse(string Url, DateTimeOffset ExpiresAt);

public static class BackupVerificationMethods
{
    public const string ReadBack = "ReadBack";
    public const string ServerSideChecksum = "ServerSideChecksum";
    public static readonly IReadOnlyList<string> ContentChecked = Array.AsReadOnly([ReadBack, ServerSideChecksum]);
}
