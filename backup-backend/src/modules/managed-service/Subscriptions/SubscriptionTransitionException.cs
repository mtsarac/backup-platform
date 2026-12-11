namespace BackupPlatform.ManagedService.Subscriptions;

public static class SubscriptionTransitionCodes
{
    public const string NotActive = "subscription_not_active";
    public const string NotSuspended = "subscription_not_suspended";
    public const string Expired = "subscription_expired";
    public const string NotOpen = "subscription_not_open";
}

public sealed class SubscriptionTransitionException(string code) : InvalidOperationException($"Subscription transition refused ({code}).")
{
    public string Code { get; } = code;
}
