namespace BackupPlatform.Contracts.Backups;

public static class BackupTaskProtocol
{
    public const string MultiDestinationCapability = "backup.multi-destination";
    public const string QuotaBoundedUploadCapability = "backup.quota-bounded-upload";
    public const string CentralUploadCapability = "storage.central-upload";
    public const string QuotaDecisionCapability = "backup.quota-decision";

    public const string UploadBandwidthLimitCapability = "backup.upload-bandwidth-limit";
}

public sealed record BackupExecutionConfiguration
{
    public string Engine { get; init; } = "mssql";
    public string Database { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public int? Port { get; init; }
    public bool IntegratedSecurity { get; init; }
    public string? DatabaseCredentialReference { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BackupPlatform.Contracts.Agents.DatabaseLoginInput? DatabaseLogin { get; init; }
    public bool Encrypt { get; init; } = true;
    public bool TrustServerCertificate { get; init; }
    public string StagingReference { get; init; } = "default";
    public string StoragePrefix { get; init; } = string.Empty;
    public bool CopyOnly { get; init; } = true;
    public string ChecksumPolicy { get; init; } = "Preferred";
    public string CompressionPolicy { get; init; } = "Preferred";
    public IReadOnlyList<BackupDestinationContract> Destinations { get; init; } = [];
    public int RequiredVerifiedReplicaCount { get; init; } = 1;
    public bool EnforceThreeTwoOne { get; init; }
    public string? SourceSite { get; init; }
    public BackupFileSelection? Files { get; init; }
    public string EncryptionPolicy { get; init; } = "Required";
}

public sealed record BackupFileSelection
{
    public IReadOnlyList<string> Paths { get; init; } = ["."];
    public IReadOnlyList<string> Includes { get; init; } = ["**"];
    public IReadOnlyList<string> Excludes { get; init; } = [];
    public string SymlinkPolicy { get; init; } = "Skip";
}

public sealed record BackupDestinationContract
{
    public string StorageProvider { get; init; } = "local";
    public Guid? StorageConnectionId { get; init; }
    public string? StorageTarget { get; init; }
    public string? StorageExecutionLocation { get; init; }
    public bool IsPrimary { get; init; }
    public bool Direct { get; init; }
    public string? MediaClass { get; init; }
    public string? Site { get; init; }
    public bool OffsiteVerified { get; init; }
}
public sealed record BackupTaskSnapshot
{
    public int Version { get; init; } = 1;
    public Guid RunId { get; init; }
    public Guid AttemptId { get; init; }
    public int AttemptNumber { get; init; }
    public Guid TenantId { get; init; }
    public Guid JobId { get; init; }
    public Guid LeaseToken { get; init; }
    public DateTimeOffset LeaseExpiresAt { get; init; }
    public string BackupType { get; init; } = "Full";
    public required BackupExecutionConfiguration Configuration { get; init; }
    public bool CancellationRequested { get; init; }
    public bool ResumeTransfer { get; init; }
    public IReadOnlyList<TransferCheckpointContract> Checkpoints { get; init; } = [];
    public long? MaxArtifactBytes { get; init; }
    public bool QuotaDecisionRequired { get; init; }
    public BackupEncryptionInstruction? Encryption { get; init; }
}

public sealed record BackupTaskStartRequest
{
    public Guid LeaseToken { get; init; }
    public string SoftwareVersion { get; init; } = string.Empty;
    public string ProtocolVersion { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
}

public sealed record BackupQuotaReservationRequest
{
    public Guid LeaseToken { get; init; }
    public long SizeBytes { get; init; }
}

public sealed record BackupQuotaReservationResponse
{
    public bool Allowed { get; init; }
}

public sealed record BackupQuotaDecisionResponse
{
    public string Decision { get; init; } = string.Empty;
    public string? Code { get; init; }
}

public sealed record BackupTaskLeaseRequest
{
    public Guid LeaseToken { get; init; }
}

public sealed record BackupTaskLeaseResponse
{
    public DateTimeOffset LeaseExpiresAt { get; init; }
    public bool CancellationRequested { get; init; }
    public bool PauseRequested { get; init; }
    public bool TimeRulePauseRequested { get; init; }
}

public sealed record BackupTaskProgressRequest
{
    public Guid LeaseToken { get; init; }
    public string Stage { get; init; } = string.Empty;
    public double? Percent { get; init; }
    public TransferCheckpointContract? Checkpoint { get; init; }
}

public sealed record BackupTaskCompletionRequest
{
    public Guid LeaseToken { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? FailureCode { get; init; }
    public string? FailureDetail { get; init; }
    public long? StagingNeededBytes { get; init; }
    public long? StagingAvailableBytes { get; init; }
    public BackupTaskArtifact? Artifact { get; init; }
    public IReadOnlyList<BackupTaskDestinationResult> Destinations { get; init; } = [];
    public BackupSkippedFiles? SkippedFiles { get; init; }
}

public sealed record BackupTaskDestinationResult
{
    public string StorageProvider { get; init; } = string.Empty;
    public Guid? StorageConnectionId { get; init; }
    public string State { get; init; } = string.Empty;
    public string Upload { get; init; } = "NotAttempted";
    public string Verification { get; init; } = "NotRun";
    public string? FailureCode { get; init; }
    public string? Key { get; init; }
    public bool ObjectMayRemain { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
public sealed record BackupSkippedFileEntry(string Path, string Reason);

public sealed record BackupSkippedFiles(int Count, IReadOnlyList<BackupSkippedFileEntry> Items);

public sealed record BackupTaskArtifact
{
    public long SizeBytes { get; init; }
    public string SourceChecksum { get; init; } = string.Empty;
    public string ArtifactChecksum { get; init; } = string.Empty;
    public string ChecksumAlgorithm { get; init; } = "sha256";
    public DateTimeOffset CreatedAt { get; init; }
    public string SourceMetadataJson { get; init; } = "{}";
    public string AppliedOptionsJson { get; init; } = "{}";
    public IReadOnlyList<BackupTaskReplica> Replicas { get; init; } = [];
    public string Format { get; init; } = ArtifactFormats.Plain;
    public string? EncryptionKeyId { get; init; }
    public int? EncryptionKeyVersion { get; init; }
    public string? EncryptionWrappedDekBase64 { get; init; }
    public IReadOnlyList<BackupTaskArtifactRecipient> EncryptionRecipients { get; init; } = [];
    public BackupChainMetadata? Chain { get; init; }
}


public sealed record BackupChainMetadata
{
    public string BackupType { get; init; } = string.Empty;
    public decimal FirstLsn { get; init; }
    public decimal LastLsn { get; init; }
    public decimal? AnchorBaseLsn { get; init; }
    public decimal? DifferentialBaseLsn { get; init; }
    public Guid? DatabaseFamilyId { get; init; }
    public Guid? RecoveryForkId { get; init; }
    public decimal? ForkPointLsn { get; init; }
    public DateTimeOffset BackupFinishedAt { get; init; }
    public DateTimeOffset? LastValidRestoreTime { get; init; }
    public int? SourceUtcOffsetMinutes { get; init; }
    public string RecoveryModel { get; init; } = string.Empty;
    public bool HasBulkLoggedData { get; init; }
    public bool IsCopyOnly { get; init; }
    public string DatabaseName { get; init; } = string.Empty;
}
public sealed record BackupTaskArtifactRecipient
{
    public string Type { get; init; } = string.Empty;
    public string KeyId { get; init; } = string.Empty;
    public int KeyVersion { get; init; }
}

public static class BackupRecipientTypes
{
    public const string TenantWrap = "tenant-wrap";
    public const string PlatformRecovery = "platform-recovery";
    public const string TenantRecovery = "tenant-recovery";
}

public sealed record BackupEncryptionRecipient
{
    public string Type { get; init; } = string.Empty;
    public int KeyVersion { get; init; }
    public string KeyId { get; init; } = string.Empty;
    public string PublicKeySpkiBase64 { get; init; } = string.Empty;
}

public static class ArtifactFormats
{
    public const string Plain = "v1-plain";
    public const string Bpe2 = "v2-bpe";
}

public sealed record BackupEncryptionInstruction
{
    public bool Required { get; init; }
    public IReadOnlyList<BackupEncryptionRecipient> Recipients { get; init; } = [];
}

public sealed record BackupTaskReplica
{
    public string StorageProvider { get; init; } = string.Empty;
    public string StorageTarget { get; init; } = string.Empty;
    public Guid? StorageConnectionId { get; init; }
    public string Key { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string Checksum { get; init; } = string.Empty;
    public string ChecksumAlgorithm { get; init; } = "sha256";
    public string VerificationState { get; init; } = string.Empty;
    public string VerificationMethod { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? VerifiedAt { get; init; }
}

public sealed record TransferCheckpointContract
{
    public string StorageProvider { get; init; } = string.Empty;
    public Guid DestinationId { get; init; }
    public long VerifiedByteOffset { get; init; }
    public string? ProviderState { get; init; }
}
