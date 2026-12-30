namespace BackupPlatform.Domain.Notifications;

public enum NotificationChannelKind
{
    Email = 1,
    Webhook = 2,
    Sms = 3
}

public enum NotificationSeverity
{
    Info = 1,
    Warning = 2,
    Critical = 3
}

public enum NotificationPhase
{
    Raised = 1,
    Recovered = 2,
    Test = 3
}

public enum NotificationDeliveryStatus
{
    Pending = 1,
    InProgress = 2,
    Sent = 3,
    Failed = 4,
    Suppressed = 5,
    Cancelled = 6
}

public enum WebhookAuthentication
{
    None = 1,
    Bearer = 2,
    Hmac = 3
}

public static class NotificationEventTypes
{
    public const string BackupFailed = "backup_failed";
    public const string BackupStale = "backup_stale";
    public const string AgentOffline = "agent_offline";
    public const string QuotaCritical = "quota_critical";
    public const string ReplicaDegraded = "replica_degraded";
    public const string StorageCapacityCritical = "storage_capacity_critical";
    public const string BackupSizeSmall = "backup_size_small";
    public const string Test = "test";
    public const string RecipientVerification = "recipient_verification";
    public const string BackupShareCreated = "backup_share_created";
    public const string BackupShareExtended = "backup_share_extended";
    public const string BackupShareRevoked = "backup_share_revoked";
    public const string BackupDeletionWarning = "backup_deletion_warning";
    public const string DemoRequestCreated = "demo_request_created";

    public const string SecurityPasswordChanged = "security_password_changed";
    public const string SecurityTemporaryPassword = "security_temporary_password";
    public const string SecurityPasswordReset = "security_password_reset";
    public const string SecurityAccountDisabled = "security_account_disabled";
    public const string SecurityAccountEnabled = "security_account_enabled";
    public const string SecurityFactorAdded = "security_factor_added";
    public const string SecurityFactorRemoved = "security_factor_removed";
    public const string SecurityRecoveryRegenerated = "security_recovery_regenerated";
    public const string SecurityRecoveryUsed = "security_recovery_used";
    public const string SecurityEmailChanged = "security_email_changed";
    public const string SecuritySuspiciousLogin = "security_suspicious_login";
    public const string SecurityRecoveryFileRenewed = "security_recovery_file_renewed";

    public static bool IsSecurity(string? value) => value is not null && value.StartsWith("security_", StringComparison.Ordinal);

    public static IReadOnlyList<string> Selectable { get; } = [BackupFailed, BackupStale, AgentOffline, QuotaCritical, ReplicaDegraded, StorageCapacityCritical, BackupSizeSmall];

    public static bool IsSelectable(string? value) => value is not null && Selectable.Contains(value);

    public static bool IsDetectable(string? value) => IsSelectable(value);
}

public static class NotificationDeliveryCodes
{
    public const string BurstLimited = "burst_limited";
    public const string ChannelDisabled = "channel_disabled";
    public const string ChannelRemoved = "channel_removed";
    public const string PolicyDisabled = "policy_disabled";
    public const string AttemptsExhausted = "attempts_exhausted";
    public const string RecipientUnverified = "recipient_unverified";
}
