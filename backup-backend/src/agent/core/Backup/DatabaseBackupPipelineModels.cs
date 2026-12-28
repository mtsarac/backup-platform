using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Backup;

public sealed record DatabaseBackupPipelineRequest
{
    public DatabaseBackupPipelineRequest(
        DatabaseEngineId engine,
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        string databaseName,
        StagingArea staging,
        StorageProviderId storage,
        StorageObjectKey storagePrefix,
        FullBackupOptions? options = null,
        StorageOverwritePolicy overwrite = StorageOverwritePolicy.Fail,
        TimeSpan? backupTimeout = null,
        TimeSpan? verifyTimeout = null,
        StagingFailurePolicy stagingOnFailure = StagingFailurePolicy.Delete)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(storagePrefix);
        if (!Enum.IsDefined(overwrite))
        {
            throw new ArgumentOutOfRangeException(nameof(overwrite), overwrite, "Unknown overwrite policy.");
        }

        if (!Enum.IsDefined(stagingOnFailure))
        {
            throw new ArgumentOutOfRangeException(nameof(stagingOnFailure), stagingOnFailure, "Unknown staging failure policy.");
        }

        Engine = engine;
        Connection = connection;
        Credential = credential;
        DatabaseName = databaseName;
        Staging = staging;
        Storage = storage;
        StoragePrefix = storagePrefix;
        Options = options ?? FullBackupOptions.None;
        Overwrite = overwrite;
        BackupTimeout = backupTimeout;
        VerifyTimeout = verifyTimeout;
        StagingOnFailure = stagingOnFailure;
    }

    public DatabaseEngineId Engine { get; }
    public DatabaseConnectionSettings Connection { get; }
    public DatabaseCredential Credential { get; }
    public string DatabaseName { get; }
    public StagingArea Staging { get; }

    public StorageProviderId Storage { get; }

    public IStorageProvider? StorageOverride { get; init; }

    public StorageObjectKey StoragePrefix { get; }

    public FullBackupOptions Options { get; }

    public StorageOverwritePolicy Overwrite { get; }

    public TimeSpan? BackupTimeout { get; }

    public TimeSpan? VerifyTimeout { get; }

    public StagingFailurePolicy StagingOnFailure { get; }

    public long? MaxArtifactBytes { get; init; }
    public Func<long, CancellationToken, Task<bool>>? AdjustQuotaReservationAsync { get; init; }

    public bool QuotaDecisionRequired { get; init; }
    public Func<long, CancellationToken, Task<bool>>? DecideQuotaAsync { get; init; }

    public IReadOnlyList<BackupPipelineDestination> Destinations { get; init; } = [];

    public IReadOnlyList<BackupPipelineDestination> EffectiveDestinations =>
        Destinations.Count > 0 ? Destinations : [new BackupPipelineDestination(Storage, StorageOverride, null, true)];

    public int RequiredVerifiedReplicas { get; init; } = 1;
    public Func<IReadOnlyList<BackupDestinationResult>, bool>? ReplicationPolicySatisfied { get; init; }

    public TimeSpan? DestinationTimeout { get; init; }

    public static readonly TimeSpan DefaultDestinationTimeout = TimeSpan.FromHours(6);

    public TimeSpan UploadStallTimeout { get; init; } = DefaultUploadStallTimeout;

    public static readonly TimeSpan DefaultUploadStallTimeout = TimeSpan.FromMinutes(2);

    public IUploadBandwidth? UploadBandwidth { get; init; }

    public ArtifactEncryption? Encryption { get; init; }
    public Guid AttemptId { get; init; }
    public DatabaseBackupType BackupType { get; init; } = DatabaseBackupType.Full;
    public bool ResumeTransfer { get; init; }
    public CancellationToken PauseToken { get; init; }
    public CancellationToken TimeRulePauseToken { get; init; }
    public CancellationToken ShutdownToken { get; init; }
    public IReadOnlyList<BackupPlatform.Contracts.Backups.TransferCheckpointContract> Checkpoints { get; init; } = [];
    public Func<BackupPlatform.Contracts.Backups.TransferCheckpointContract, CancellationToken, Task>? RecordCheckpointAsync { get; init; }
}

public sealed record BackupPipelineDestination(StorageProviderId Storage, IStorageProvider? StorageOverride = null, Guid? ConnectionId = null, bool IsPrimary = false);

public enum ArtifactTransformKind
{
    Compression = 1,
    Encryption
}

public sealed record ArtifactSeal(string KeyId, int KeyVersion, byte[] WrappedDek, IReadOnlyList<ArtifactRecipientRef> Recipients);

public sealed record ArtifactRecipientRef(string Type, string KeyId, int KeyVersion);

public sealed record ArtifactTransform(ArtifactTransformKind Kind, string Algorithm);

public sealed record BackupSourceFile(string FileName, long SizeBytes, ContentChecksum Checksum);

public sealed record BackupArtifactInfo(
    string FileName,
    long SizeBytes,
    ContentChecksum Checksum,
    bool IsSourceFile,
    IReadOnlyList<ArtifactTransform> Transforms,
    ArtifactSeal? Seal = null);

public sealed record BackupReplicaInfo(
    StorageLocation Location,
    long SizeBytes,
    ContentChecksum Checksum,
    StorageVerificationStatus VerificationStatus,
    StorageVerificationMethod VerificationMethod,
    DateTimeOffset VerifiedAt);

public sealed record BackupStageRecord(BackupExecutionStage Stage, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

public enum DatabaseBackupStatus
{
    Succeeded = 1,
    Failed,
    Cancelled,
    Paused
}

public enum BackupDestinationState
{
    Verified = 1,
    Failed,
    Cancelled
}

public sealed record BackupDestinationResult(
    BackupPipelineDestination Destination,
    BackupDestinationState State,
    BackupReplicaInfo? Replica,
    BackupFailure? Failure,
    bool Uploaded,
    StorageObjectKey? Key,
    bool ObjectMayRemain,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt);

public sealed record DatabaseBackupPipelineResult
{
    public required DatabaseBackupStatus Status { get; init; }

    public required BackupExecutionStage FinalStage { get; init; }

    public BackupFailure? Failure { get; init; }
    public string? PauseReason { get; init; }

    public DatabaseBackupType BackupType { get; init; } = DatabaseBackupType.Full;

    public DatabaseBackupSource? Source { get; init; }

    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset FinishedAt { get; init; }

    public DateTimeOffset? BackupStartedAt { get; init; }
    public DateTimeOffset? BackupFinishedAt { get; init; }

    public BackupOptionsOutcome? Options { get; init; }

    public BackupPreCheckReport? PreCheck { get; init; }

    public BackupVerification Verification { get; init; } = BackupVerification.NotRun;

    public BackupSourceFile? SourceFile { get; init; }
    public BackupArtifactInfo? Artifact { get; init; }

    public IReadOnlyList<BackupDestinationResult> Destinations { get; init; } = [];

    public BackupReplicaInfo? Replica => Destinations.Select(destination => destination.Replica).FirstOrDefault(replica => replica is not null);

    public IReadOnlyList<BackupWarning> Warnings { get; init; } = [];

    public StagingCleanup StagingCleanup { get; init; } = StagingCleanup.NotNeeded;

    public IReadOnlyList<BackupFailure> CleanupFailures { get; init; } = [];

    public IReadOnlyList<BackupStageRecord> Stages { get; init; } = [];
    public DatabaseBackupChainMetadata? ChainMetadata { get; init; }
    public SkippedFilesReport? SkippedFiles { get; init; }
}
