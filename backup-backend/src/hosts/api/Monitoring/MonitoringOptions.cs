namespace BackupPlatform.Api.Monitoring;

public sealed class MonitoringOptions
{
    public const int DefaultSilentAgentAfterMinutes = 15;
    public const int DefaultSweepIntervalSeconds = 300;
    public const int DefaultReminderHours = 24;
    public const int DefaultAlertHourlyCap = 20;
    public const int DefaultConditionRetentionDays = 30;
    public const int DefaultDeliveryMaxAttempts = 6;
    public const int DefaultDeliveryRetryBaseSeconds = 30;
    public const int DefaultDeliveryRetryMaxSeconds = 3600;

    public bool AlertsEnabled { get; set; } = true;

    public int SilentAgentAfterMinutes { get; set; } = DefaultSilentAgentAfterMinutes;

    public int SweepIntervalSeconds { get; set; } = DefaultSweepIntervalSeconds;

    public int ReminderHours { get; set; } = DefaultReminderHours;

    public int AlertHourlyCap { get; set; } = DefaultAlertHourlyCap;

    public bool RecoveryNotificationsEnabled { get; set; } = true;

    public int ConditionRetentionDays { get; set; } = DefaultConditionRetentionDays;

    public int DeliveryMaxAttempts { get; set; } = DefaultDeliveryMaxAttempts;

    public int DeliveryRetryBaseSeconds { get; set; } = DefaultDeliveryRetryBaseSeconds;

    public int DeliveryRetryMaxSeconds { get; set; } = DefaultDeliveryRetryMaxSeconds;

    public TimeSpan SilentAgentAfter => TimeSpan.FromMinutes(SilentAgentAfterMinutes);

    public TimeSpan SweepInterval => TimeSpan.FromSeconds(SweepIntervalSeconds);

    public TimeSpan ConditionRetention => TimeSpan.FromDays(ConditionRetentionDays);

    public TimeSpan DeliveryRetryBase => TimeSpan.FromSeconds(DeliveryRetryBaseSeconds);

    public TimeSpan DeliveryRetryMax => TimeSpan.FromSeconds(DeliveryRetryMaxSeconds);

    public void ThrowIfInvalid()
    {
        if (SilentAgentAfterMinutes <= 0)
        {
            throw new InvalidOperationException($"Monitoring:SilentAgentAfterMinutes must be greater than zero (was {SilentAgentAfterMinutes}).");
        }
        if (SweepIntervalSeconds < 5)
        {
            throw new InvalidOperationException($"Monitoring:SweepIntervalSeconds must be at least 5 (was {SweepIntervalSeconds}).");
        }
        if (ReminderHours is < 0 or > 168)
        {
            throw new InvalidOperationException($"Monitoring:ReminderHours must be between 0 and 168 (was {ReminderHours}).");
        }
        if (AlertHourlyCap is < 1 or > 200)
        {
            throw new InvalidOperationException($"Monitoring:AlertHourlyCap must be between 1 and 200 (was {AlertHourlyCap}).");
        }
        if (ConditionRetentionDays < 1)
        {
            throw new InvalidOperationException($"Monitoring:ConditionRetentionDays must be at least 1 (was {ConditionRetentionDays}).");
        }
        if (DeliveryMaxAttempts is < 1 or > 20)
        {
            throw new InvalidOperationException($"Monitoring:DeliveryMaxAttempts must be between 1 and 20 (was {DeliveryMaxAttempts}).");
        }
        if (DeliveryRetryBaseSeconds < 1 || DeliveryRetryMaxSeconds < DeliveryRetryBaseSeconds)
        {
            throw new InvalidOperationException("Monitoring:DeliveryRetryBaseSeconds must be at least 1 and not exceed Monitoring:DeliveryRetryMaxSeconds.");
        }
    }
}
