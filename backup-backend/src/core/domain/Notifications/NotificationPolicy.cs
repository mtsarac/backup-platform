using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Notifications;

public sealed class NotificationPolicy : ITenantOwned
{
    public const int MinimumStaleAfterHours = 1, MaximumStaleAfterHours = 720;
    public const int MinimumAgentOfflineMinutes = 5, MaximumAgentOfflineMinutes = 1440;
    public const int MaximumReminderIntervalHours = 168;
    public const int MinimumPerHour = 1, MaximumPerHour = 200;
    public const int DefaultStaleAfterHours = 48;
    public const int DefaultAgentOfflineAfterMinutes = 15;
    public const int DefaultReminderIntervalHours = 24;
    public const int DefaultMaxNotificationsPerHour = 30;
    public const NotificationSeverity DefaultMinimumSeverity = NotificationSeverity.Warning;

    private NotificationPolicy()
    {
        TenantId = null!;
        EventTypes = [];
        ChannelKinds = [];
    }

    private NotificationPolicy(Guid id, TenantId tenantId, DateTimeOffset now)
    {
        BackupGuard.Id(id);
        ArgumentNullException.ThrowIfNull(tenantId);
        Id = id;
        TenantId = tenantId;
        EventTypes = [.. NotificationEventTypes.Selectable];
        ChannelKinds = [NotificationChannelKind.Email, NotificationChannelKind.Webhook, NotificationChannelKind.Sms];
        MinimumSeverity = DefaultMinimumSeverity;
        RecoveryNotifications = true;
        Enabled = true;
        ActiveSince = BackupGuard.Timestamp(now);
        StaleAfterHours = DefaultStaleAfterHours;
        AgentOfflineAfterMinutes = DefaultAgentOfflineAfterMinutes;
        ReminderIntervalHours = DefaultReminderIntervalHours;
        MaxNotificationsPerHour = DefaultMaxNotificationsPerHour;
        CreatedAt = BackupGuard.Timestamp(now);
        UpdatedAt = CreatedAt;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public bool Enabled { get; private set; }
    public DateTimeOffset? ActiveSince { get; private set; }
    public IReadOnlyList<string> EventTypes { get; private set; }
    public NotificationSeverity MinimumSeverity { get; private set; }
    public IReadOnlyList<NotificationChannelKind> ChannelKinds { get; private set; }
    public bool RecoveryNotifications { get; private set; }
    public int StaleAfterHours { get; private set; }
    public int AgentOfflineAfterMinutes { get; private set; }
    public int ReminderIntervalHours { get; private set; }
    public int MaxNotificationsPerHour { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static NotificationPolicy Defaults(TenantId tenantId, DateTimeOffset now) => new(Guid.NewGuid(), tenantId, now);

    public bool Admits(string eventType, NotificationSeverity severity) =>
        Enabled && NotificationEventTypes.IsSelectable(eventType) && severity >= DefaultMinimumSeverity;

    public bool Update(bool enabled, bool recoveryNotifications, DateTimeOffset now)
    {
        if (Enabled == enabled && RecoveryNotifications == recoveryNotifications) return false;
        if (enabled && !Enabled) ActiveSince = BackupGuard.Timestamp(now);
        Enabled = enabled;
        RecoveryNotifications = recoveryNotifications;
        UpdatedAt = BackupGuard.Timestamp(now);
        return true;
    }
}
