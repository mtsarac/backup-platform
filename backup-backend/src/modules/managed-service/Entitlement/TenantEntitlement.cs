using BackupPlatform.Domain.Identity;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;

namespace BackupPlatform.ManagedService.Entitlement;

public enum EntitlementStatus
{
    NoSubscription = 0,
    Active = 1,
    Suspended = 2,
    Expired = 3
}

public enum EntitlementOperation
{
    StartNewBackupRun,
    RetryAdmittedBackupRun,
    ViewExistingBackups,
    DownloadExistingBackups,
    Restore,
    ManualDelete,
    RetentionCleanup,
    AgentConnectivity
}

public sealed record TenantEntitlement(
    TenantId TenantId, EntitlementStatus Status, SubscriptionId? SubscriptionId, PlanId? PlanId, EffectiveStorageLimit? StorageLimit)
{
    public const string SubscriptionRequiredCode = "subscription_required";

    public static TenantEntitlement Resolve(TenantId tenantId, TenantSubscription? current, Plan? plan, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        if (current is null)
        {
            return new TenantEntitlement(tenantId, EntitlementStatus.NoSubscription, null, null, null);
        }
        if (plan is null || plan.Id != current.PlanId)
        {
            throw new ArgumentException("The plan must be the current subscription's plan.", nameof(plan));
        }
        var status = current.EffectiveStatusAt(now) switch
        {
            SubscriptionStatus.Active => EntitlementStatus.Active,
            SubscriptionStatus.Suspended => EntitlementStatus.Suspended,
            _ => EntitlementStatus.Expired
        };
        var limit = status == EntitlementStatus.Expired
            ? new EffectiveStorageLimit(false, 0, EffectiveStorageLimitSource.Plan)
            : EffectiveStorageLimit.Resolve(plan.StorageLimitBytes, current.Override);
        return new TenantEntitlement(tenantId, status, current.Id, current.PlanId, limit);
    }

    public bool Permits(EntitlementOperation operation) =>
        operation != EntitlementOperation.StartNewBackupRun || Status == EntitlementStatus.Active;

    public string? DenialCode(EntitlementOperation operation) => Permits(operation) ? null : SubscriptionRequiredCode;
}
