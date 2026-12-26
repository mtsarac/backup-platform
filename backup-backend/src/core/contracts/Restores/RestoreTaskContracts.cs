namespace BackupPlatform.Contracts.Restores;

public static class RestoreTaskTypes
{
    public const string DatabaseRestore = "database-restore";
    public const string DatabaseRestorePrecheck = "database-restore-precheck";
    public const string DatabaseRestoreDiscovery = "database-restore-discovery";
    public const string PrecheckCapability = "mssql.restore.precheck";
    public const string DiscoveryCapability = "mssql.restore.discovery";
    public const string DatabaseRestoreVerification = "database-restore-verification";
    public const string DatabaseRestoreCleanup = "database-restore-cleanup";
    public const string MssqlVerificationCapability = "mssql.restore.verification";
    public const string PostgresVerificationCapability = "postgres.restore.verification";
}

public static class RestoreTaskProtocol
{
    public const int CurrentVersion = 3;

    public static bool IsSupported(int version) => version == CurrentVersion;
}

public sealed record RestoreTaskSnapshot
{
    public int Version { get; init; } = RestoreTaskProtocol.CurrentVersion;
    public string Engine { get; init; } = "mssql";
    public string Purpose { get; init; } = "Execution";
    public Guid OperationId { get; init; }
    public Guid AttemptId { get; init; }
    public int AttemptNumber { get; init; }
    public Guid TenantId { get; init; }
    public Guid LeaseToken { get; init; }
    public DateTimeOffset LeaseExpiresAt { get; init; }
    public IReadOnlyList<RestoreTaskPart> Parts { get; init; } = [];
    public DateTimeOffset? StopAt { get; init; }
    public DateTimeOffset? EndOfLogAfterClockChange { get; init; }
    public int? ClockChangeMinutes { get; init; }
    public required RestoreTaskTarget Target { get; init; }
    public string DatabaseName { get; init; } = string.Empty;
    public string Mode { get; init; } = "NewDatabase";
    public RestoreTaskOptions Options { get; init; } = new();
    public string StagingReference { get; init; } = "default";
    public bool CancellationRequested { get; init; }
    public Guid ArtifactId => Parts.Count > 0 ? Parts[0].ArtifactId : Guid.Empty;

    public Guid ReplicaId => Parts.Count > 0 ? Parts[0].ReplicaId : Guid.Empty;

    public RestoreTaskSource? Source => Parts.Count > 0 ? Parts[0].Source : null;

}

public sealed record RestoreTaskPart
{
    public int Ordinal { get; init; }
    public Guid ArtifactId { get; init; }
    public Guid ReplicaId { get; init; }
    public string BackupType { get; init; } = "Full";
    public required RestoreTaskSource Source { get; init; }
}

public sealed record RestoreTaskSource
{
    public string StorageProvider { get; init; } = string.Empty;
    public string StorageTarget { get; init; } = string.Empty;
    public string StorageKey { get; init; } = string.Empty;
    public string StorageExecutionLocation { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string Checksum { get; init; } = string.Empty;
    public string ChecksumAlgorithm { get; init; } = "sha256";
    public string Access { get; init; } = string.Empty;
    public string Format { get; init; } = BackupPlatform.Contracts.Backups.ArtifactFormats.Plain;
    public string SourceChecksum { get; init; } = string.Empty;
}

public sealed record ArtifactKeyUnwrapResponse
{
    public string DekBase64 { get; init; } = string.Empty;
}

public sealed record RestoreTaskTarget
{
    public string Host { get; init; } = string.Empty;
    public int? Port { get; init; }
    public bool IntegratedSecurity { get; init; }
    public string? DatabaseCredentialReference { get; init; }
    public bool Encrypt { get; init; } = true;
    public bool TrustServerCertificate { get; init; }
}

public sealed record RestoreTaskOptions
{
    public bool TerminateActiveConnections { get; init; }
    public bool VerifyChecksum { get; init; } = true;
    public bool VerifyBackup { get; init; } = true;
    public RestoreFileSelection? Files { get; init; }
    public IReadOnlyList<string>? SourcePaths { get; init; }
}

public sealed record RestoreFileSelection(IReadOnlyList<string>? Paths = null, string RelativeDirectory = "");

public sealed record RestoreTaskCompletionRequest
{
    public Guid LeaseToken { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? FailureCode { get; init; }
    public string TargetState { get; init; } = string.Empty;
    public RestoreTaskResult? Result { get; init; }
}

public sealed record RestoreTaskResult
{
    public IReadOnlyList<RestorePreCheckItemResult> PreCheck { get; init; } = [];
    public IReadOnlyList<RestoreWarningResult> Warnings { get; init; } = [];
    public RestoreSourceBackupSummary? SourceBackup { get; init; }
    public RestoreTargetServerSummary? TargetServer { get; init; }
    public RestoreDiscoveryResult? Discovery { get; init; }
    public IReadOnlyList<RestoreFileMappingResult> FileMappings { get; init; } = [];
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public DateTimeOffset? RestoreStartedAt { get; init; }
    public DateTimeOffset? RestoreFinishedAt { get; init; }
    public bool ChecksumVerified { get; init; }
    public bool BackupVerified { get; init; }
    public string? DatabaseState { get; init; }
    public string? TargetStateNote { get; init; }
    public RestoreVerificationResult? Verification { get; init; }
    public string? RetainedDatabaseName { get; init; }
    public IReadOnlyList<RestoreTaskPartOutcome> Parts { get; init; } = [];
}

public sealed record RestoreTaskPartOutcome(int Ordinal, Guid ArtifactId, Guid ReplicaId, string BackupType, string Outcome, string? FailureCode = null);

public static class RestoreTaskPartOutcomes
{
    public const string Applied = "Applied";
    public const string Failed = "Failed";
    public const string NotApplied = "NotApplied";
    public const string Cancelled = "Cancelled";
}

public sealed record RestoreVerificationResult
{
    public IReadOnlyList<RestorePreCheckItemResult> Checks { get; init; } = [];
    public int? UserTableCount { get; init; }
    public int? ReadableTableCount { get; init; }
    public string Cleanup { get; init; } = RestoreVerificationCleanupOutcomes.NotCreated;
    public string? CleanupReasonCode { get; init; }
}

public static class RestoreVerificationCleanupOutcomes
{
    public const string Dropped = "Dropped";
    public const string NotCreated = "NotCreated";
    public const string Failed = "Failed";

    public static bool IsRemoved(string? outcome) => outcome is Dropped or NotCreated;
}

public sealed record RestoreCleanupSnapshot
{
    public int Version { get; init; } = 1;
    public string Engine { get; init; } = "mssql";
    public Guid OperationId { get; init; }
    public Guid TenantId { get; init; }
    public Guid LeaseToken { get; init; }
    public DateTimeOffset LeaseExpiresAt { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string DatabaseName { get; init; } = string.Empty;
    public required RestoreTaskTarget Target { get; init; }
}

public sealed record RestoreCleanupCompletionRequest
{
    public Guid LeaseToken { get; init; }
    public string Outcome { get; init; } = string.Empty;
    public string? FailureCode { get; init; }
}

public sealed record RestorePreCheckItemResult(string CheckId, string Status, string ReasonCode, string Message);

public sealed record RestoreWarningResult(string Code, string Message);

public sealed record RestoreSourceBackupSummary
{
    public string DatabaseName { get; init; } = string.Empty;
    public string BackupType { get; init; } = string.Empty;
    public string? SourceServerName { get; init; }
    public string? SourceServerVersion { get; init; }
    public DateTimeOffset? BackupStartedAt { get; init; }
    public DateTimeOffset? BackupFinishedAt { get; init; }
    public int Position { get; init; }
    public long BackupSizeBytes { get; init; }
    public int? CompatibilityLevel { get; init; }
    public string? Collation { get; init; }
    public bool IsCopyOnly { get; init; }
    public bool HasChecksums { get; init; }
    public bool IsCompressed { get; init; }
}

public sealed record RestoreTargetServerSummary
{
    public string? ServerName { get; init; }
    public string? InstanceName { get; init; }
    public string? Version { get; init; }
    public string? Edition { get; init; }
    public string? HostPlatform { get; init; }
}

public sealed record RestoreFileMappingResult
{
    public string LogicalName { get; init; } = string.Empty;
    public string FileType { get; init; } = string.Empty;
    public string? FileGroupName { get; init; }
    public string? SourcePhysicalName { get; init; }
    public string? TargetPhysicalName { get; init; }
    public long SizeBytes { get; init; }
}

public sealed record RestoreDiscoveryResult
{
    public required RestoreDiscoveredInstance Instance { get; init; }
    public IReadOnlyList<RestoreDiscoveredDatabase> Databases { get; init; } = [];
}

public sealed record RestoreDiscoveredInstance(
    string Engine, string ServerName, string? InstanceName = null, string? Version = null, string? Edition = null, string? HostPlatform = null);

public sealed record RestoreDiscoveredDatabase(string Name, bool IsSystem, string Availability);
