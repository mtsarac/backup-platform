namespace BackupPlatform.Domain.Notifications;

public readonly record struct NotificationDeliveryCompletion(
    NotificationDeliveryStatus Status, string? ErrorCode, DateTimeOffset? NextAttemptAt, DateTimeOffset? SentAt, DateTimeOffset? CompletedAt);

public static class NotificationDeliveryTransitions
{
    public static NotificationDeliveryCompletion Complete(NotificationDeliveryStatus status, string? code, DateTimeOffset? nextAttemptAt, DateTimeOffset now)
    {
        var terminal = status != NotificationDeliveryStatus.Pending;
        return new(status, code, terminal ? null : nextAttemptAt ?? now,
            status == NotificationDeliveryStatus.Sent ? now : null, terminal ? now : null);
    }
}
