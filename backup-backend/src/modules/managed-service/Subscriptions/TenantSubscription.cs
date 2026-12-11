using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.ManagedService.Plans;

namespace BackupPlatform.ManagedService.Subscriptions;

public sealed class TenantSubscription : ITenantOwned
{
    private TenantSubscription()
    {
        Id = null!;
        TenantId = null!;
        PlanId = null!;
    }

    private TenantSubscription(
        SubscriptionId id, TenantId tenantId, PlanId planId, StorageLimitOverride limitOverride,
        DateTimeOffset startsAt, DateTimeOffset? endsAt, UserId? assignedBy, DateTimeOffset now)
    {
        Id = id;
        TenantId = tenantId;
        PlanId = planId;
        Status = SubscriptionStatus.Active;
        StartsAt = startsAt.ToUniversalTime();
        EndsAt = endsAt?.ToUniversalTime();
        StorageLimitOverrideKind = limitOverride.Kind;
        StorageLimitOverrideBytes = limitOverride.Bytes;
        AssignedByUserId = assignedBy;
        CreatedAt = now.ToUniversalTime();
        UpdatedAt = CreatedAt;
    }

    public SubscriptionId Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public PlanId PlanId { get; private set; }
    public SubscriptionStatus Status { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset? EndsAt { get; private set; }
    public StorageLimitOverrideKind StorageLimitOverrideKind { get; private set; }
    public long? StorageLimitOverrideBytes { get; private set; }
    public UserId? AssignedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public StorageLimitOverride Override => StorageLimitOverride.From(StorageLimitOverrideKind, StorageLimitOverrideBytes);

    public bool IsOpen => Status is SubscriptionStatus.Active or SubscriptionStatus.Suspended;

    public static TenantSubscription Start(
        TenantId tenantId, PlanId planId, StorageLimitOverride limitOverride, DateTimeOffset now, DateTimeOffset? endsAt, UserId assignedBy)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(planId);
        ArgumentNullException.ThrowIfNull(assignedBy);
        if (endsAt is { } end && end <= now)
        {
            throw new InvalidManagedServiceRequestException("endsAt", "invalid_value");
        }
        return new TenantSubscription(SubscriptionId.New(), tenantId, planId, limitOverride, now, endsAt, assignedBy, now);
    }

    public bool IsPastEnd(DateTimeOffset now) => IsOpen && EndsAt is { } end && end <= now;

    public SubscriptionStatus EffectiveStatusAt(DateTimeOffset now) => IsPastEnd(now) ? SubscriptionStatus.Expired : Status;

    public void Suspend(DateTimeOffset now)
    {
        if (Status == SubscriptionStatus.Expired || IsPastEnd(now))
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.Expired);
        }
        if (Status != SubscriptionStatus.Active)
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.NotActive);
        }
        Status = SubscriptionStatus.Suspended;
        UpdatedAt = now.ToUniversalTime();
    }

    public void Resume(DateTimeOffset now)
    {
        if (Status == SubscriptionStatus.Expired || IsPastEnd(now))
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.Expired);
        }
        if (Status != SubscriptionStatus.Suspended)
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.NotSuspended);
        }
        Status = SubscriptionStatus.Active;
        UpdatedAt = now.ToUniversalTime();
    }

    public void Expire(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.NotOpen);
        }
        Status = SubscriptionStatus.Expired;
        EndsAt ??= Later(now, StartsAt);
        UpdatedAt = now.ToUniversalTime();
    }

    public void End(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.NotOpen);
        }
        if (IsPastEnd(now))
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.Expired);
        }
        Status = SubscriptionStatus.Expired;
        EndsAt = Later(now, StartsAt);
        UpdatedAt = now.ToUniversalTime();
    }

    public void Supersede(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.NotOpen);
        }
        if (IsPastEnd(now))
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.Expired);
        }
        Status = SubscriptionStatus.Superseded;
        EndsAt = Later(now, StartsAt);
        UpdatedAt = now.ToUniversalTime();
    }

    public bool ChangeOverride(StorageLimitOverride limitOverride, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.NotOpen);
        }
        if (IsPastEnd(now))
        {
            throw new SubscriptionTransitionException(SubscriptionTransitionCodes.Expired);
        }
        if (limitOverride == Override)
        {
            return false;
        }
        StorageLimitOverrideKind = limitOverride.Kind;
        StorageLimitOverrideBytes = limitOverride.Bytes;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    private static DateTimeOffset Later(DateTimeOffset first, DateTimeOffset second) =>
        (first >= second ? first : second).ToUniversalTime();
}
