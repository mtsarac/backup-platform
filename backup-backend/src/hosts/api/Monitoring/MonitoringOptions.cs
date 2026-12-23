namespace BackupPlatform.Api.Monitoring;

public sealed class MonitoringOptions
{
    public const int DefaultSilentAgentAfterMinutes = 15;
    public const int DefaultSweepIntervalSeconds = 300;
    public const int DefaultReminderHours = 24;
    public const int DefaultAlertHourlyCap = 20;
    public const int DefaultPublicHttpsTimeoutSeconds = 10;
    public const int DefaultPublicHttpsWarningDays = 14;
    public const int DefaultAgentCertificateWarningDays = 7;
    public const int DefaultIssuerCertificateWarningDays = 30;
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

    public int AgentCertificateWarningDays { get; set; } = DefaultAgentCertificateWarningDays;

    public int IssuerCertificateWarningDays { get; set; } = DefaultIssuerCertificateWarningDays;

    public int DeliveryMaxAttempts { get; set; } = DefaultDeliveryMaxAttempts;

    public int DeliveryRetryBaseSeconds { get; set; } = DefaultDeliveryRetryBaseSeconds;

    public int DeliveryRetryMaxSeconds { get; set; } = DefaultDeliveryRetryMaxSeconds;

    public PublicHttpsMonitoringOptions PublicHttps { get; set; } = new();

    public TimeSpan SilentAgentAfter => TimeSpan.FromMinutes(SilentAgentAfterMinutes);

    public TimeSpan SweepInterval => TimeSpan.FromSeconds(SweepIntervalSeconds);

    public TimeSpan ConditionRetention => TimeSpan.FromDays(ConditionRetentionDays);

    public TimeSpan DeliveryRetryBase => TimeSpan.FromSeconds(DeliveryRetryBaseSeconds);

    public TimeSpan DeliveryRetryMax => TimeSpan.FromSeconds(DeliveryRetryMaxSeconds);

    public TimeSpan PublicHttpsTimeout => TimeSpan.FromSeconds(PublicHttps.TimeoutSeconds);

    public TimeSpan PublicHttpsWarning => TimeSpan.FromDays(PublicHttps.WarningDays);

    public TimeSpan AgentCertificateWarning => TimeSpan.FromDays(AgentCertificateWarningDays);

    public TimeSpan IssuerCertificateWarning => TimeSpan.FromDays(IssuerCertificateWarningDays);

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
        if (!string.IsNullOrWhiteSpace(PublicHttps.Endpoint))
        {
            if (!Uri.TryCreate(PublicHttps.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(endpoint.Host) || endpoint.Port is < 1 or > 65535)
            {
                throw new InvalidOperationException("Monitoring:PublicHttps:Endpoint must be an absolute https URL.");
            }
        }
        if (PublicHttps.TimeoutSeconds is < 1 or > 300)
        {
            throw new InvalidOperationException($"Monitoring:PublicHttps:TimeoutSeconds must be between 1 and 300 (was {PublicHttps.TimeoutSeconds}).");
        }
        if (PublicHttps.WarningDays is < 0 or > 3650)
        {
            throw new InvalidOperationException($"Monitoring:PublicHttps:WarningDays must be between 0 and 3650 (was {PublicHttps.WarningDays}).");
        }
        if (AgentCertificateWarningDays is < 0 or > 3650)
        {
            throw new InvalidOperationException($"Monitoring:AgentCertificateWarningDays must be between 0 and 3650 (was {AgentCertificateWarningDays}).");
        }
        if (IssuerCertificateWarningDays is < 0 or > 3650)
        {
            throw new InvalidOperationException($"Monitoring:IssuerCertificateWarningDays must be between 0 and 3650 (was {IssuerCertificateWarningDays}).");
        }
    }
}

public sealed class PublicHttpsMonitoringOptions
{
    public string? Endpoint { get; set; }

    public int TimeoutSeconds { get; set; } = MonitoringOptions.DefaultPublicHttpsTimeoutSeconds;

    public int WarningDays { get; set; } = MonitoringOptions.DefaultPublicHttpsWarningDays;

    public Uri? EndpointUri => string.IsNullOrWhiteSpace(Endpoint) ? null : new Uri(Endpoint, UriKind.Absolute);
}
