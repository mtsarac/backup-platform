namespace BackupPlatform.BackupProviders.Abstractions.Database;

public enum DatabaseBackupType
{
    Full = 1,
    Differential,
    TransactionLog
}

public enum BackupExecutionStage
{
    Preparing = 0,
    BackingUp,
    Verifying,
    HashingSource,
    PreparingArtifact,
    HashingArtifact,
    Uploading,
    VerifyingReplica,
    Completed,
    Failed,
    Cancelled
}

public sealed record BackupProgress
{
    public BackupProgress(BackupExecutionStage stage, double? percent, long? bytes, long? totalBytes, DateTimeOffset timestamp)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown backup stage.");
        }

        if (percent is < 0 or > 100 || percent is double.NaN)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), percent, "Percent is 0..100.");
        }

        if (bytes is < 0 || totalBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), "Byte counts are not negative.");
        }

        Stage = stage;
        Percent = percent;
        Bytes = bytes;
        TotalBytes = totalBytes;
        Timestamp = timestamp;
    }

    public BackupExecutionStage Stage { get; }
    public double? Percent { get; }
    public long? Bytes { get; }
    public long? TotalBytes { get; }
    public DateTimeOffset Timestamp { get; }
}

public enum BackupFailureKind
{
    PreCheckFailed = 1,
    SqlBackupFailed,
    VerificationFailed,
    SourceHashFailed,
    ArtifactPreparationFailed,
    StorageWriteFailed,
    ReplicaVerificationFailed,
    CleanupFailed,
    Cancelled
}

public enum BackupFailureCause
{
    Unclassified = 0,

    DatabaseUnavailable,

    Timeout,

    DatabaseNotFound,

    InvalidConfiguration,

    Unsupported,

    AuthenticationFailed,

    PermissionDenied,

    StagingInvalid,

    StorageUnavailable,

    SnapshotFailed,

    StorageAuthenticationFailed,

    StorageHostKeyMismatch,

    StorageUnsupportedSecurity,

    StorageShareNotFound,

    StorageFolderNotFound,

    StorageTlsNotOffered,

    StorageCertificateUntrusted,

    StorageCertificateMismatch,

    StorageTlsSessionReuseRequired,

    ServerCertificateUntrusted,
    ServerTlsUnavailable,

    AgentNotConfigured,

    NetworkDenied,

    StorageScopeNotConfigured,

    FileAccessDenied,

    FileLocked,

    FileBackupFailed,

    StagingDiskFull,

    FolderIsLink
}

public sealed record BackupFailure
{
    public BackupFailure(BackupFailureKind kind, BackupExecutionStage stage, string reasonCode, string message, BackupFailureCause cause = BackupFailureCause.Unclassified)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown failure kind.");
        }

        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown backup stage.");
        }

        if (!Enum.IsDefined(cause))
        {
            throw new ArgumentOutOfRangeException(nameof(cause), cause, "Unknown failure cause.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Kind = kind;
        Stage = stage;
        ReasonCode = reasonCode;
        Message = message;
        Cause = cause;
    }

    public BackupFailureKind Kind { get; }

    public BackupExecutionStage Stage { get; }

    public string ReasonCode { get; }
    public string Message { get; }

    public BackupFailureCause Cause { get; }
    public long? StagingNeededBytes { get; init; }
    public long? StagingAvailableBytes { get; init; }
    public string? FailureDetail { get; init; }
}

public sealed record BackupWarning
{
    public BackupWarning(string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Code = code;
        Message = message;
    }

    public string Code { get; }
    public string Message { get; }
}
public sealed record SkippedFileEntry(string Path, string Reason);

public sealed record SkippedFilesReport(int Count, IReadOnlyList<SkippedFileEntry> Items);

public enum BackupOptionMode
{
    Off = 0,
    IfSupported,
    Required
}

public sealed record FullBackupOptions
{
    public FullBackupOptions(
        BackupOptionMode copyOnly = BackupOptionMode.Off,
        BackupOptionMode checksum = BackupOptionMode.Off,
        BackupOptionMode compression = BackupOptionMode.Off)
    {
        CopyOnly = Validate(copyOnly, nameof(copyOnly));
        Checksum = Validate(checksum, nameof(checksum));
        Compression = Validate(compression, nameof(compression));
    }

    public static FullBackupOptions None { get; } = new();

    public BackupOptionMode CopyOnly { get; }

    public BackupOptionMode Checksum { get; }

    public BackupOptionMode Compression { get; }
    public FileBackupSelection? Files { get; init; }

    private static BackupOptionMode Validate(BackupOptionMode mode, string name) =>
        Enum.IsDefined(mode) ? mode : throw new ArgumentOutOfRangeException(name, mode, "Unknown option mode.");
}

public sealed record AppliedFullBackupOptions(bool CopyOnly, bool Checksum, bool Compression);

public sealed record BackupOptionsOutcome(FullBackupOptions Requested, AppliedFullBackupOptions Applied);

public enum StagingFailurePolicy
{
    Delete = 0,

    Keep
}

public sealed record FullBackupRequest
{
    public TimeProvider? Clock { get; init; }

    public static readonly TimeSpan DefaultBackupTimeout = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultVerifyTimeout = TimeSpan.FromHours(2);

    private static readonly TimeSpan MinimumTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumTimeout = TimeSpan.FromDays(7);

    public FullBackupRequest(
        string databaseName,
        StagingArea staging,
        string stagedFileName,
        FullBackupOptions? options = null,
        TimeSpan? backupTimeout = null,
        TimeSpan? verifyTimeout = null,
        StagingFailurePolicy onFailure = StagingFailurePolicy.Delete,
        DatabaseBackupType type = DatabaseBackupType.Full)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedFileName);
        if (stagedFileName.Any(char.IsControl) || stagedFileName.IndexOfAny(['/', '\\', ':']) >= 0 || stagedFileName is "." or "..")
        {
            throw new ArgumentException("The staged file name is a simple name without directory components.", nameof(stagedFileName));
        }

        if (!Enum.IsDefined(onFailure))
        {
            throw new ArgumentOutOfRangeException(nameof(onFailure), onFailure, "Unknown staging failure policy.");
        }

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown backup type.");
        }

        DatabaseName = databaseName;
        Staging = staging;
        StagedFileName = stagedFileName;
        Options = options ?? FullBackupOptions.None;
        BackupTimeout = ValidateTimeout(backupTimeout ?? DefaultBackupTimeout, nameof(backupTimeout));
        VerifyTimeout = ValidateTimeout(verifyTimeout ?? DefaultVerifyTimeout, nameof(verifyTimeout));
        OnFailure = onFailure;
        Type = type;
    }

    public string DatabaseName { get; }
    public StagingArea Staging { get; }

    public string StagedFileName { get; }

    public FullBackupOptions Options { get; }

    public TimeSpan BackupTimeout { get; }

    public TimeSpan VerifyTimeout { get; }

    public StagingFailurePolicy OnFailure { get; }

    public DatabaseBackupType Type { get; }

    private static TimeSpan ValidateTimeout(TimeSpan value, string name) =>
        value < MinimumTimeout || value > MaximumTimeout
            ? throw new ArgumentOutOfRangeException(name, value, $"Timeouts must be between {MinimumTimeout} and {MaximumTimeout}.")
            : TimeSpan.FromSeconds(Math.Ceiling(value.TotalSeconds));
}

public sealed record DatabaseBackupSource(
    DatabaseInstanceInfo Instance,
    string DatabaseName,
    IReadOnlyDictionary<string, string> Details);

public sealed record StagedBackupFile(DatabaseServerPath ServerPath, AgentPath AgentPath, string FileName, long SizeBytes);

public enum BackupVerificationStatus
{
    NotRun = 0,
    Passed,
    Failed
}

public sealed record BackupVerification(
    BackupVerificationStatus Status,
    string Method,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt)
{
    public static BackupVerification NotRun { get; } = new(BackupVerificationStatus.NotRun, "none", null, null);
}

public enum StagingCleanupStatus
{
    NotNeeded = 0,
    Deleted,

    Kept,

    Failed
}

public sealed record StagingCleanup(StagingCleanupStatus Status, string? ReasonCode = null)
{
    public static StagingCleanup NotNeeded { get; } = new(StagingCleanupStatus.NotNeeded);
}

public enum FullBackupStatus
{
    Succeeded = 1,
    Failed,
    Cancelled
}

public sealed record FullBackupResult
{
    public FullBackupResult(
        FullBackupStatus status,
        BackupFailure? failure,
        DatabaseBackupSource? source,
        BackupOptionsOutcome? options,
        DateTimeOffset startedAt,
        DateTimeOffset finishedAt,
        DateTimeOffset? backupStartedAt,
        DateTimeOffset? backupFinishedAt,
        StagedBackupFile? stagedFile,
        BackupVerification verification,
        IEnumerable<BackupWarning> warnings,
        StagingCleanup cleanup)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown backup status.");
        }

        ArgumentNullException.ThrowIfNull(verification);
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentNullException.ThrowIfNull(cleanup);

        if (status == FullBackupStatus.Succeeded)
        {
            if (failure is not null || stagedFile is null || source is null || options is null
                || verification.Status != BackupVerificationStatus.Passed)
            {
                throw new ArgumentException("A successful backup has a verified staged file, source and options and no failure.", nameof(status));
            }
        }
        else if (failure is null || stagedFile is not null
            || (status == FullBackupStatus.Cancelled) != (failure.Kind == BackupFailureKind.Cancelled))
        {
            throw new ArgumentException("A failed or cancelled backup has a matching failure and no handed-over staged file.", nameof(status));
        }

        Status = status;
        Failure = failure;
        Source = source;
        Options = options;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        BackupStartedAt = backupStartedAt;
        BackupFinishedAt = backupFinishedAt;
        StagedFile = stagedFile;
        Verification = verification;
        Warnings = warnings.ToArray();
        Cleanup = cleanup;
    }

    public FullBackupStatus Status { get; }
    public BackupFailure? Failure { get; }
    public DatabaseBackupSource? Source { get; }
    public BackupOptionsOutcome? Options { get; }

    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset FinishedAt { get; }

    public DateTimeOffset? BackupStartedAt { get; }
    public DateTimeOffset? BackupFinishedAt { get; }

    public StagedBackupFile? StagedFile { get; }

    public BackupVerification Verification { get; }
    public IReadOnlyList<BackupWarning> Warnings { get; }

    public StagingCleanup Cleanup { get; }
    public DatabaseBackupChainMetadata? ChainMetadata { get; init; }
    public SkippedFilesReport? SkippedFiles { get; init; }
}

public sealed record DatabaseBackupChainMetadata(
    string BackupType,
    decimal FirstLsn,
    decimal LastLsn,
    decimal? AnchorBaseLsn,
    decimal? DifferentialBaseLsn,
    Guid? DatabaseFamilyId,
    Guid? RecoveryForkId,
    decimal? ForkPointLsn,
    DateTimeOffset BackupFinishedAt,
    DateTimeOffset? LastValidRestoreTime,
    string RecoveryModel,
    bool HasBulkLoggedData,
    bool IsCopyOnly,
    string DatabaseName,
    int? SourceUtcOffsetMinutes = null);

public static class DatabaseBackupTypeNames
{
    public const string Full = "Full";
    public const string Differential = "Differential";
    public const string TransactionLog = "TransactionLog";
}
