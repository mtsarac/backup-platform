namespace BackupPlatform.BackupProviders.Abstractions.Database;

public enum DatabaseRestoreMode
{
    NewDatabase = 1,
    ReplaceExistingDatabase = 2,
    IsolatedVerification = 3
}

public enum RestoreExecutionStage
{
    Preparing = 0,
    DownloadingArtifact,
    VerifyingChecksum,
    InspectingBackup,
    PreparingTarget,
    Restoring,
    Finalizing,
    Verifying,
    CleaningUp,
    Completed,
    Failed,
    Cancelled
}

public sealed record RestoreProgress
{
    public RestoreProgress(RestoreExecutionStage stage, double? percent, long? bytes, long? totalBytes, DateTimeOffset timestamp)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown restore stage.");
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

    public RestoreExecutionStage Stage { get; }
    public double? Percent { get; }
    public long? Bytes { get; }
    public long? TotalBytes { get; }
    public DateTimeOffset Timestamp { get; }
}

public enum RestoreBackupKind
{
    Database = 1,
    Differential,
    TransactionLog,
    Other
}

public sealed record RestoreBackupHeader(
    string DatabaseName,
    RestoreBackupKind Kind,
    Version? SourceServerVersion,
    string? SourceServerName,
    int? CompatibilityLevel,
    string? Collation,
    DateTime? BackupStartedAt,
    DateTime? BackupFinishedAt,
    int Position,
    long BackupSizeBytes,
    bool IsCopyOnly,
    bool HasChecksums,
    bool IsCompressed,
    bool IsEncrypted,
    Guid? FamilyGuid,
    bool HasBulkLoggedData = false);

public enum RestoreFileKind
{
    Data = 1,
    Log,
    FullText,
    FileStream,
    Other
}

public sealed record RestoreBackupFile(string LogicalName, string SourcePhysicalName, RestoreFileKind Kind, string? FileGroupName, long SizeBytes);

public sealed record RestoreBackupInspection(
    RestoreBackupHeader Header,
    IReadOnlyList<RestoreBackupFile> Files,
    bool VerifyOnlyPassed,
    DateTimeOffset? VerifyStartedAt,
    DateTimeOffset? VerifyFinishedAt,
    IReadOnlyDictionary<string, string>? EngineDetails = null, IReadOnlyList<string>? SourceFolders = null);

public sealed record RestoreFileMapping(string LogicalName, RestoreFileKind Kind, string SourcePhysicalName, DatabaseServerPath TargetPath, long SizeBytes, string? FileGroupName = null);

public sealed record RestoreTargetInfo(
    DatabaseInstanceInfo Instance,
    DatabaseServerPath? DefaultDataDirectory,
    DatabaseServerPath? DefaultLogDirectory,
    bool DatabaseExists,
    string? DatabaseState);

public sealed record RestorePlan
{
    public RestorePlan(IReadOnlyList<RestoreFileMapping> mappings, RestoreTargetInfo target, IEnumerable<BackupWarning>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(target);

        if (mappings.Select(mapping => mapping.TargetPath.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mappings.Count
            || mappings.Select(mapping => mapping.LogicalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mappings.Count)
        {
            throw new ArgumentException("Restore destinations and logical names must be unique.", nameof(mappings));
        }

        Mappings = mappings;
        Target = target;
        Warnings = warnings?.ToArray() ?? [];
    }

    public IReadOnlyList<RestoreFileMapping> Mappings { get; }
    public RestoreTargetInfo Target { get; }
    public IReadOnlyList<BackupWarning> Warnings { get; }
}

public enum RestoreFailureKind
{
    PreCheckFailed = 1,
    BackupInvalid,
    SqlRestoreFailed,
    Cancelled,
    FileRestoreFailed
}

public sealed record RestoreFailure
{
    public RestoreFailure(RestoreFailureKind kind, RestoreExecutionStage stage, string reasonCode, string message, BackupFailureCause cause = BackupFailureCause.Unclassified)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown failure kind.");
        }

        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown restore stage.");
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

    public RestoreFailureKind Kind { get; }
    public RestoreExecutionStage Stage { get; }
    public string ReasonCode { get; }
    public string Message { get; }
    public BackupFailureCause Cause { get; }
}

public enum DatabaseRestoreTargetState
{
    NotModified = 1,
    Online,
    PartiallyRestored,
    Unknown
}

public enum DatabaseRestoreStatus
{
    Succeeded = 1,
    Failed,
    Cancelled
}


public sealed record RestorePreCheckRequest
{
    public RestorePreCheckRequest(string databaseName, DatabaseRestoreMode mode, bool terminateActiveConnections, long? backupSizeBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown restore mode.");
        }

        if (backupSizeBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(backupSizeBytes), backupSizeBytes, "The backup size is not negative.");
        }

        DatabaseName = databaseName;
        Mode = mode;
        TerminateActiveConnections = terminateActiveConnections;
        BackupSizeBytes = backupSizeBytes;
    }

    public string DatabaseName { get; }
    public DatabaseRestoreMode Mode { get; }

    public bool TerminateActiveConnections { get; }

    public long? BackupSizeBytes { get; }
    public FileRestoreSelection? Files { get; init; }
}

public sealed record RestoreInspectionRequest
{
    public TimeProvider? Clock { get; init; }

    public static readonly TimeSpan DefaultVerifyTimeout = TimeSpan.FromHours(2);

    public RestoreInspectionRequest(DatabaseServerPath serverFile, bool runVerifyOnly, TimeSpan? verifyTimeout = null, AgentPath? agentFile = null)
    {
        ArgumentNullException.ThrowIfNull(serverFile);
        var timeout = verifyTimeout ?? DefaultVerifyTimeout;
        if (timeout < TimeSpan.FromSeconds(1) || timeout > TimeSpan.FromDays(7))
        {
            throw new ArgumentOutOfRangeException(nameof(verifyTimeout), timeout, "Timeouts must be between 1 second and 7 days.");
        }

        ServerFile = serverFile;
        AgentFile = agentFile;
        RunVerifyOnly = runVerifyOnly;
        VerifyTimeout = TimeSpan.FromSeconds(Math.Ceiling(timeout.TotalSeconds));
    }

    public DatabaseServerPath ServerFile { get; }

    public AgentPath? AgentFile { get; }

    public bool RunVerifyOnly { get; }

    public TimeSpan VerifyTimeout { get; }
}

public sealed record RestoreInspectionResult
{
    public RestoreInspectionResult(RestoreBackupInspection? inspection, RestoreFailure? failure, IEnumerable<BackupWarning>? warnings = null)
    {
        if ((inspection is null) == (failure is null))
        {
            throw new ArgumentException("An inspection either succeeds with an inspection or fails with a failure.");
        }

        Inspection = inspection;
        Failure = failure;
        Warnings = warnings?.ToArray() ?? [];
    }

    public RestoreBackupInspection? Inspection { get; }
    public RestoreFailure? Failure { get; }
    public IReadOnlyList<BackupWarning> Warnings { get; }
}

public sealed record RestorePlanRequest(string DatabaseName, DatabaseRestoreMode Mode, bool TerminateActiveConnections, RestoreBackupInspection Inspection, FileRestoreSelection? Files = null);

public sealed record RestorePlanResult
{
    public RestorePlanResult(BackupPreCheckReport report, RestorePlan? plan)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.CanProceed != (plan is not null))
        {
            throw new ArgumentException("A plan exists exactly when the checks did not fail.", nameof(plan));
        }

        Report = report;
        Plan = plan;
    }

    public BackupPreCheckReport Report { get; }
    public RestorePlan? Plan { get; }
}

public sealed record DatabaseRestoreStep(DatabaseServerPath ServerFile, RestoreBackupInspection Inspection, AgentPath? AgentFile = null);

public sealed record DatabaseRestoreRequest
{
    public TimeProvider? Clock { get; init; }

    public static readonly TimeSpan DefaultRestoreTimeout = TimeSpan.FromHours(12);

    public DatabaseRestoreRequest(
        string databaseName,
        IReadOnlyList<DatabaseRestoreStep> steps,
        DatabaseRestoreMode mode,
        bool terminateActiveConnections,
        RestorePlan plan,
        TimeSpan? restoreTimeout = null,
        DateTimeOffset? stopAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(plan);
        if (steps.Count == 0 || steps.Any(step => step is null))
        {
            throw new ArgumentException("A restore has at least one step.", nameof(steps));
        }
        if (steps[0].Inspection.Header.Kind != RestoreBackupKind.Database)
        {
            throw new ArgumentException("A restore starts with a full database backup.", nameof(steps));
        }
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown restore mode.");
        }

        var timeout = restoreTimeout ?? DefaultRestoreTimeout;
        if (timeout < TimeSpan.FromSeconds(1) || timeout > TimeSpan.FromDays(7))
        {
            throw new ArgumentOutOfRangeException(nameof(restoreTimeout), timeout, "Timeouts must be between 1 second and 7 days.");
        }

        DatabaseName = databaseName;
        Steps = steps;
        Mode = mode;
        TerminateActiveConnections = terminateActiveConnections;
        Plan = plan;
        RestoreTimeout = TimeSpan.FromSeconds(Math.Ceiling(timeout.TotalSeconds));
        StopAt = stopAt;
    }

    public string DatabaseName { get; }
    public IReadOnlyList<DatabaseRestoreStep> Steps { get; }
    public DatabaseRestoreMode Mode { get; }
    public bool TerminateActiveConnections { get; }
    public RestorePlan Plan { get; }
    public TimeSpan RestoreTimeout { get; }
    public DateTimeOffset? StopAt { get; init; }
    public DateTimeOffset? EndOfLogAfterClockChange { get; init; }
    public int? ClockChangeMinutes { get; init; }
    public FileRestoreSelection? Files { get; init; }
}

public sealed record DatabaseRestoreResult
{
    public DatabaseRestoreResult(
        DatabaseRestoreStatus status,
        RestoreFailure? failure,
        DatabaseRestoreTargetState targetState,
        string? databaseState,
        DateTimeOffset startedAt,
        DateTimeOffset finishedAt,
        DateTimeOffset? restoreStartedAt,
        DateTimeOffset? restoreFinishedAt,
        IReadOnlyList<RestoreFileMapping> fileMappings,
        IEnumerable<BackupWarning> warnings,
        string? retainedDatabaseName = null,
        IEnumerable<DatabaseRestoreStepOutcome>? stepOutcomes = null)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown restore status.");
        }

        if (!Enum.IsDefined(targetState))
        {
            throw new ArgumentOutOfRangeException(nameof(targetState), targetState, "Unknown target state.");
        }

        ArgumentNullException.ThrowIfNull(fileMappings);
        ArgumentNullException.ThrowIfNull(warnings);
        if (status == DatabaseRestoreStatus.Succeeded)
        {
            if (failure is not null || targetState != DatabaseRestoreTargetState.Online)
            {
                throw new ArgumentException("A successful restore has no failure and an online target.", nameof(status));
            }
        }
        else if (failure is null || targetState == DatabaseRestoreTargetState.Online
            || (status == DatabaseRestoreStatus.Cancelled) != (failure.Kind == RestoreFailureKind.Cancelled))
        {
            throw new ArgumentException("A failed or cancelled restore has a matching failure and a target that is not an online restore.", nameof(status));
        }

        Status = status;
        Failure = failure;
        TargetState = targetState;
        DatabaseState = databaseState;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        RestoreStartedAt = restoreStartedAt;
        RestoreFinishedAt = restoreFinishedAt;
        FileMappings = fileMappings;
        Warnings = warnings.ToArray();
        if (retainedDatabaseName is not null && (status != DatabaseRestoreStatus.Succeeded || !RestoreDatabaseNames.IsRollbackName(retainedDatabaseName)))
        {
            throw new ArgumentException("Only a successful restore can retain a platform rollback database.", nameof(retainedDatabaseName));
        }

        RetainedDatabaseName = retainedDatabaseName;
        StepOutcomes = stepOutcomes?.ToArray() ?? [];
    }

    public DatabaseRestoreStatus Status { get; }
    public RestoreFailure? Failure { get; }
    public DatabaseRestoreTargetState TargetState { get; }

    public string? DatabaseState { get; }

    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset FinishedAt { get; }

    public DateTimeOffset? RestoreStartedAt { get; }
    public DateTimeOffset? RestoreFinishedAt { get; }
    public IReadOnlyList<RestoreFileMapping> FileMappings { get; }
    public IReadOnlyList<BackupWarning> Warnings { get; }

    public string? RetainedDatabaseName { get; }

    public IReadOnlyList<DatabaseRestoreStepOutcome> StepOutcomes { get; }
}

public sealed record DatabaseRestoreStepOutcome(int Ordinal, RestoreBackupKind Kind, string Outcome, string? FailureCode = null);

public static class RestoreReasonCodes
{
    public const string ServerCertificateUntrusted = "server-certificate-untrusted";

    public const string TargetDatabaseExists = "target-database-exists";

    public const string TargetDatabaseMissing = "target-database-missing";

    public const string TargetInUse = "target-database-in-use";

    public const string TargetProtected = "target-database-protected";

    public const string BackupTypeUnsupported = "backup-type-unsupported";

    public const string TargetVersionTooOld = "target-version-too-old";

    public const string InsufficientDiskSpace = "disk-space-insufficient";

    public const string FileMappingFailed = "file-mapping-failed";

    public const string FileTargetNotWritable = "file-target-not-writable";

    public const string FileLocked = "file-locked";

    public const string FileDiskFull = "file-disk-full";

    public const string FileTargetExists = "file-target-exists";

    public const string FileRestoreFailed = "file-restore-failed";
}
