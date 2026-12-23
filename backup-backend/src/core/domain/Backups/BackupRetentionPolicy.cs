namespace BackupPlatform.Domain.Backups;

public sealed record BackupRetentionPolicy
{
    public static readonly TimeSpan MinimumKeepForLimit = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaximumKeepForLimit = TimeSpan.FromDays(3650);
    public static readonly TimeSpan MinimumDeleteGraceLimit = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaximumDeleteGraceLimit = TimeSpan.FromDays(365);

    public static BackupRetentionPolicy Default { get; } = new();

    public bool Enabled { get; init; } = true;

    public TimeSpan KeepFor { get; init; } = TimeSpan.FromDays(30);

    public TimeSpan DeleteGracePeriod { get; init; } = TimeSpan.FromHours(24);

    public BackupRetentionPolicy Validate()
    {
        if (KeepFor < MinimumKeepForLimit || KeepFor > MaximumKeepForLimit) throw new ArgumentException("KeepFor is out of range.");
        if (DeleteGracePeriod < MinimumDeleteGraceLimit || DeleteGracePeriod > MaximumDeleteGraceLimit) throw new ArgumentException("DeleteGracePeriod is out of range.");
        return this;
    }

    public DateTimeOffset? ExpiresAt(DateTimeOffset completedAt) => Enabled ? BackupGuard.Timestamp(completedAt + KeepFor) : null;
}

public enum BackupDeleteReason
{
    RetentionExpired = 1,
    Manual,
    PlanExpired,
    TenantDeleted
}

public static class BackupDeleteFailureCodes
{
    public const string StorageNotConfigured = "storage_not_configured";
    public const string DeleteNotSupported = "delete_not_supported";
    public const string InvalidLocation = "invalid_location";
    public const string AccessDenied = "access_denied";
    public const string NetworkDenied = "network_denied";
    public const string HostKeyMismatch = "host_key_mismatch";
    public const string StorageUnavailable = "storage_unavailable";
    public const string IoError = "io_error";
    public const string DeleteNotVerified = "delete_not_verified";
    public const string Unexpected = "unexpected";
    public const string AgentUnavailable = "agent_unavailable";
    public const string AgentRevoked = "agent_revoked";
    public const string StorageMoving = "storage_moving";
    public const string NeededForRestore = "needed_for_restore";

    public static bool NeedsOperator(string code) => code is StorageNotConfigured or DeleteNotSupported or InvalidLocation or AccessDenied or NetworkDenied or HostKeyMismatch;
}
