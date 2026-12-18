using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;

namespace BackupPlatform.ManagedService.Administration;

public interface IManagedServiceStore
{
    Task<PagedResult<PlanView>> ListPlansAsync(bool? enabled, ListQuery query, CancellationToken cancellationToken);

    Task<ManagedServiceChange<PlanView>> CreatePlanAsync(Plan plan, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<ManagedServiceChange<PlanView>> UpdatePlanAsync(
        PlanId planId, string name, long? storageLimitBytes, string? quotaPolicyReference, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<ManagedServiceChange<PlanView>> SetPlanEnabledAsync(PlanId planId, bool enabled, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<(bool TenantExists, SubscriptionRecord? Current)> GetCurrentSubscriptionAsync(TenantId tenantId, CancellationToken cancellationToken);

    Task<PagedResult<SubscriptionRecord>?> ListSubscriptionsAsync(TenantId tenantId, ListQuery query, DateTimeOffset now, SubscriptionStatus? status, CancellationToken cancellationToken);

    Task<ManagedServiceChange<SubscriptionAssignment>> AssignPlanAsync(
        TenantId tenantId, PlanId planId, StorageLimitOverride limitOverride, DateTimeOffset? endsAt, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<ManagedServiceChange<SubscriptionRecord>> SuspendAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<ManagedServiceChange<SubscriptionRecord>> ResumeAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<ManagedServiceChange<SubscriptionRecord>> RemoveAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<ManagedServiceChange<SubscriptionRecord>> SetStorageLimitOverrideAsync(
        TenantId tenantId, StorageLimitOverride limitOverride, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}
