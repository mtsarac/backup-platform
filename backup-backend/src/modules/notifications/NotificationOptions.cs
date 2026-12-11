namespace BackupPlatform.Notifications;

public sealed class NotificationOptions
{
    public bool Enabled { get; init; } = true;

    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan DeliveryPollInterval { get; init; } = TimeSpan.FromSeconds(5);

    public int DeliveryBatchSize { get; init; } = 20;

    public int MaxConcurrentDeliveries { get; init; } = 4;

    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(2);

    public int MaxAttempts { get; init; } = 6;

    public TimeSpan BackoffBase { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan BackoffMax { get; init; } = TimeSpan.FromHours(1);

    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan FlapCooldown { get; init; } = TimeSpan.FromMinutes(15);

    public int MaxChannelsPerTenant { get; init; } = 20;

    public int TestNotificationsPerChannelPerHour { get; init; } = 5;

    public int MaxNotificationsPerHourCeiling { get; init; } = 200;

    public string[] AllowedPrivateNetworks { get; init; } = [];

    public int[] AdditionalHttpsPorts { get; init; } = [];

    public string? PublicBaseUrl { get; init; }

    public int TestNotificationsPerTenantPerHour { get; init; } = 20;

    public TimeSpan RecipientLinkWindow { get; init; } = TimeSpan.FromMinutes(1);

    public int RecipientLinkAttemptsPerToken { get; init; } = 10;

    public int RecipientLinkInvalidPerClient { get; init; } = 20;

    public bool IsHttpsPortAllowed(int port) => port == 443 || AdditionalHttpsPorts.Contains(port);

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (SweepInterval < TimeSpan.FromSeconds(5)) problems.Add("SweepInterval must be at least 5 seconds.");
        if (DeliveryPollInterval < TimeSpan.FromSeconds(1)) problems.Add("DeliveryPollInterval must be at least one second.");
        if (DeliveryBatchSize is < 1 or > 500) problems.Add("DeliveryBatchSize must be between 1 and 500.");
        if (MaxConcurrentDeliveries is < 1 or > 64) problems.Add("MaxConcurrentDeliveries must be between 1 and 64.");
        if (MaxAttempts is < 1 or > 20) problems.Add("MaxAttempts must be between 1 and 20.");
        if (BackoffBase < TimeSpan.FromSeconds(1) || BackoffMax < BackoffBase) problems.Add("BackoffBase must be at least one second and not exceed BackoffMax.");
        if (SendTimeout < TimeSpan.FromSeconds(1) || LeaseDuration < SendTimeout * 3) problems.Add("LeaseDuration must be at least three times SendTimeout.");
        else if (DeliveryBatchSize >= 1 && MaxConcurrentDeliveries >= 1 && LeaseDuration <= SendTimeout * Math.Ceiling(DeliveryBatchSize / (double)MaxConcurrentDeliveries))
            problems.Add("LeaseDuration must exceed SendTimeout times the number of sends a worker runs one after another (DeliveryBatchSize divided by MaxConcurrentDeliveries, rounded up), or a claimed delivery is taken over before its turn.");
        if (FlapCooldown < TimeSpan.Zero) problems.Add("FlapCooldown must not be negative.");
        if (MaxChannelsPerTenant < 1) problems.Add("MaxChannelsPerTenant must be at least 1.");
        if (TestNotificationsPerChannelPerHour < 1) problems.Add("TestNotificationsPerChannelPerHour must be at least 1.");
        if (MaxNotificationsPerHourCeiling < 1) problems.Add("MaxNotificationsPerHourCeiling must be at least 1.");
        foreach (var network in AllowedPrivateNetworks)
            if (!System.Net.IPNetwork.TryParse(network, out _)) problems.Add($"AllowedPrivateNetworks entry '{network}' is not a CIDR range.");
        if (AdditionalHttpsPorts.Any(port => port is < 1 or > 65535)) problems.Add("AdditionalHttpsPorts entries must be between 1 and 65535.");
        if (TestNotificationsPerTenantPerHour < 1) problems.Add("TestNotificationsPerTenantPerHour must be at least 1.");
        if (RecipientLinkWindow < TimeSpan.FromSeconds(1) || RecipientLinkAttemptsPerToken < 1 || RecipientLinkInvalidPerClient < 1) problems.Add("RecipientLinkWindow must be at least one second and the recipient link limits at least 1.");
        if (PublicBaseUrl is not null && (!Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http") || url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0))
            problems.Add("PublicBaseUrl must be an absolute http(s) URL without credentials, query or fragment.");
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid notification configuration: " + string.Join(" ", problems));
    }
}
