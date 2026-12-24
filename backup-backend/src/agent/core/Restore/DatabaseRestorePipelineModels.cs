using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Restore;

public enum RestorePipelinePurpose
{
    Execution,
    Precheck,
    Verification
}

public enum VerificationCleanup
{
    NotCreated,
    Dropped,
    Failed
}

public sealed record RestoreVerificationOutcome(RestoreVerificationReport? Report, VerificationCleanup Cleanup, string? CleanupReasonCode = null);

public sealed record ArtifactDecryption(ContentChecksum SourceChecksum, Func<CancellationToken, Task<byte[]>> UnwrapDek);

public sealed record RestoreDiscoveryRequest(DatabaseEngineId Engine, DatabaseConnectionSettings Connection, DatabaseCredential Credential);

public sealed record DatabaseRestorePartRequest
{
    public required StorageProviderId Storage { get; init; }
    public IStorageProvider? StorageOverride { get; init; }
    public required StorageObjectKey StorageKey { get; init; }
    public required long ExpectedSizeBytes { get; init; }
    public required ContentChecksum ExpectedChecksum { get; init; }
    public ArtifactDecryption? Decryption { get; init; }
    public string BackupType { get; init; } = "Full";
}

public sealed record DatabaseRestorePipelineRequest
{
    public DatabaseRestorePipelineRequest(
        DatabaseEngineId engine,
        DatabaseConnectionSettings connection,
        DatabaseCredential credential,
        string databaseName,
        DatabaseRestoreMode mode,
        StagingArea staging,
        Guid tenantId,
        IReadOnlyList<DatabaseRestorePartRequest> parts,
        bool terminateActiveConnections = false,
        bool verifyChecksum = true,
        bool verifyBackup = true,
        TimeSpan? verifyTimeout = null,
        TimeSpan? restoreTimeout = null,
        RestorePipelinePurpose purpose = RestorePipelinePurpose.Execution,
        DateTimeOffset? stopAt = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0 || parts.Any(part => part is null))
        {
            throw new ArgumentException("A restore has at least one part.", nameof(parts));
        }
        if (purpose != RestorePipelinePurpose.Execution && parts.Count != 1)
        {
            throw new ArgumentException("A precheck or verification restores exactly one part.", nameof(parts));
        }
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown restore mode.");
        }
        if (!Enum.IsDefined(purpose))
        {
            throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "Unknown restore purpose.");
        }

        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A restore belongs to a tenant.", nameof(tenantId));
        }

        Engine = engine;
        Purpose = purpose;
        Connection = connection;
        Credential = credential;
        DatabaseName = databaseName;
        Mode = mode;
        Staging = staging;
        TenantId = tenantId;
        Parts = parts;
        TerminateActiveConnections = terminateActiveConnections;
        VerifyChecksum = verifyChecksum;
        VerifyBackup = verifyBackup;
        VerifyTimeout = verifyTimeout;
        RestoreTimeout = restoreTimeout;
        StopAt = stopAt;
    }

    public DatabaseEngineId Engine { get; }
    public RestorePipelinePurpose Purpose { get; }
    public DatabaseConnectionSettings Connection { get; }
    public DatabaseCredential Credential { get; }

    public string DatabaseName { get; }
    public DatabaseRestoreMode Mode { get; }
    public StagingArea Staging { get; }
    public IReadOnlyList<DatabaseRestorePartRequest> Parts { get; }

    public FileRestoreSelection? Files { get; init; }

    public Guid TenantId { get; }

    public bool TerminateActiveConnections { get; }

    public bool VerifyChecksum { get; }

    public bool VerifyBackup { get; }

    public TimeSpan? VerifyTimeout { get; }

    public TimeSpan? RestoreTimeout { get; }

    public DateTimeOffset? StopAt { get; }

    public DateTimeOffset? EndOfLogAfterClockChange { get; init; }
    public int? ClockChangeMinutes { get; init; }
}

public sealed record RestoreStageRecord(RestoreExecutionStage Stage, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

public sealed record RestorePipelineFailure(string Code, RestoreExecutionStage Stage, string ReasonCode, string Message, int? Part = null);

public sealed record DatabaseRestorePipelineResult
{
    public required DatabaseRestoreStatus Status { get; init; }

    public required RestoreExecutionStage FinalStage { get; init; }

    public RestorePipelineFailure? Failure { get; init; }

    public required DatabaseRestoreTargetState TargetState { get; init; }

    public string? DatabaseState { get; init; }

    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset FinishedAt { get; init; }

    public DateTimeOffset? RestoreStartedAt { get; init; }
    public DateTimeOffset? RestoreFinishedAt { get; init; }

    public IReadOnlyList<BackupPreCheckItem> PreCheck { get; init; } = [];

    public RestoreBackupInspection? Inspection { get; init; }
    public RestorePlan? Plan { get; init; }
    public DatabaseInstanceDiscovery? Discovery { get; init; }

    public IReadOnlyList<RestoreFileMapping> FileMappings { get; init; } = [];

    public IReadOnlyList<BackupWarning> Warnings { get; init; } = [];

    public bool ChecksumVerified { get; init; }

    public bool BackupVerified { get; init; }

    public StagingCleanup StagingCleanup { get; init; } = StagingCleanup.NotNeeded;

    public IReadOnlyList<RestoreStageRecord> Stages { get; init; } = [];

    public RestoreVerificationOutcome? Verification { get; init; }

    public string? RetainedDatabaseName { get; init; }

    public IReadOnlyList<DatabaseRestoreStepOutcome> StepOutcomes { get; init; } = [];
}
