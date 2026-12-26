namespace BackupPlatform.BackupProviders.Abstractions.Database;

public enum BackupPreCheckStatus
{
    Passed = 0,

    Warning,

    Failed,

    Skipped
}

public static class BackupPreCheckIds
{
    public const string ServerReachable = "server.reachable";
    public const string Authentication = "server.authentication";
    public const string ServerInstance = "server.instance";
    public const string DatabaseExists = "database.exists";
    public const string DatabaseState = "database.state";
    public const string BackupCapability = "database.backup-capability";
    public const string BackupPermission = "permission.backup";
    public const string StagingPathFormat = "staging.path-format";

    public const string StagingAgentAccess = "staging.agent-access";

    public const string StagingServerWritable = "staging.server-writable";

    public const string StagingMapping = "staging.mapping";

    public const string StagingDiskSpace = "staging.disk-space";

    public static string RequestedCapability(DatabaseCapabilityId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return $"requested.{id.Value}";
    }
}

public sealed record BackupPreCheckItem
{
    public BackupPreCheckItem(string checkId, BackupPreCheckStatus status, string reasonCode, string message, BackupFailureCause cause = BackupFailureCause.Unclassified)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown pre-check status.");
        }

        if (!Enum.IsDefined(cause))
        {
            throw new ArgumentOutOfRangeException(nameof(cause), cause, "Unknown failure cause.");
        }

        CheckId = checkId;
        Status = status;
        ReasonCode = reasonCode;
        Message = message;
        Cause = cause;
    }

    public string CheckId { get; }
    public BackupPreCheckStatus Status { get; }

    public string ReasonCode { get; }

    public string Message { get; }

    public BackupFailureCause Cause { get; }
    public long? StagingNeededBytes { get; init; }
    public long? StagingAvailableBytes { get; init; }
    public string? FailureDetail { get; init; }
}

public sealed class BackupPreCheckReport
{
    public BackupPreCheckReport(IEnumerable<BackupPreCheckItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        Items = items.ToArray();
        if (Items.Any(item => item is null))
        {
            throw new ArgumentException("A pre-check report must not contain null items.", nameof(items));
        }

        Status = Items.Any(item => item.Status == BackupPreCheckStatus.Failed) ? BackupPreCheckStatus.Failed
            : Items.Any(item => item.Status == BackupPreCheckStatus.Warning) ? BackupPreCheckStatus.Warning
            : BackupPreCheckStatus.Passed;
    }

    public IReadOnlyList<BackupPreCheckItem> Items { get; }

    public BackupPreCheckStatus Status { get; }

    public bool CanProceed => Status != BackupPreCheckStatus.Failed;
}

public sealed record DatabaseServerPath
{
    public DatabaseServerPath(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public bool IsWindowsStyle =>
        (Value.Length >= 3 && char.IsAsciiLetter(Value[0]) && Value[1] == ':' && Value[2] is '\\' or '/')
        || Value.StartsWith(@"\\", StringComparison.Ordinal);

    public DatabaseServerPath Combine(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName is "." or ".." || fileName.Any(char.IsControl) || fileName.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            throw new ArgumentException("A server file name is a simple name without directory components.", nameof(fileName));
        }

        var separator = IsWindowsStyle ? '\\' : '/';
        return new DatabaseServerPath(Value.TrimEnd('/', '\\') + separator + fileName);
    }

    public override string ToString() => Value;
}

public sealed record FullBackupPreCheckRequest
{
    public FullBackupPreCheckRequest(
        string databaseName,
        IEnumerable<DatabaseCapabilityId>? requestedCapabilities = null,
        StagingArea? staging = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        DatabaseName = databaseName;
        RequestedCapabilities = requestedCapabilities?.Distinct().ToArray() ?? [];
        Staging = staging;
    }

    public string DatabaseName { get; }

    public IReadOnlyList<DatabaseCapabilityId> RequestedCapabilities { get; }

    public StagingArea? Staging { get; }
    public FileBackupSelection? Files { get; init; }
    public DatabaseBackupType BackupType { get; init; } = DatabaseBackupType.Full;
}
