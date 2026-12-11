using BackupPlatform.Domain.Identity;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;

namespace BackupPlatform.ManagedService.Administration;

public sealed record PlanView(
    PlanId PlanId, string Name, bool Enabled, long? StorageLimitBytes, string? QuotaPolicyReference, int PolicyConfigurationVersion,
    bool IsSystem, string? SystemKey, int TenantCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SubscriptionRecord(TenantSubscription Subscription, Plan Plan, string? AssignedByDisplayName);

public sealed record SubscriptionView(
    SubscriptionId SubscriptionId, TenantId TenantId, PlanId PlanId, string PlanName, long? PlanStorageLimitBytes,
    SubscriptionStatus Status, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, StorageLimitOverride StorageLimitOverride,
    EffectiveStorageLimit EffectiveStorageLimit, UserId? AssignedByUserId, string? AssignedByDisplayName,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record TenantSubscriptionState(TenantId TenantId, SubscriptionView? Subscription);

public sealed record SubscriptionAssignment(SubscriptionRecord Subscription, SubscriptionId? SupersededSubscriptionId);

public sealed record SubscriptionAssignmentView(SubscriptionView Subscription, SubscriptionId? SupersededSubscriptionId);

public enum ManagedServiceOutcome
{
    Changed = 1,
    Unchanged = 2,
    TenantNotFound = 3,
    PlanNotFound = 4,
    SubscriptionNotFound = 5,
    PlanNameTaken = 6,
    PlanDisabled = 7,
    SystemPlanImmutable = 8,
    PlanAlreadyAssigned = 9,
    InvalidTransition = 10,
    ConcurrentUpdate = 11,
    QuotaPolicyNotFound = 12,
    QuotaPolicyKeyTaken = 13,
    QuotaPolicyDisabled = 14
}

public sealed record ManagedServiceChange<T>(ManagedServiceOutcome Outcome, T? Value = default, string? Code = null) where T : class;
