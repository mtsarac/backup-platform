using BackupPlatform.Domain.Identity;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Subscriptions;

namespace BackupPlatform.ManagedService.Quota;

public static class QuotaStateResolver
{
    public static QuotaState Resolve(
        EffectiveStorageLimit? limit, QuotaEnforcementMode enforcement, int warningPercent, int criticalPercent, long usedBytes, long reservedBytes)
    {
        if (limit is not { IsUnlimited: false, Bytes: { } limitBytes } || enforcement == QuotaEnforcementMode.None)
        {
            return QuotaState.Unlimited;
        }
        var committed = Committed(usedBytes, reservedBytes);
        if (limitBytes <= 0 || committed >= limitBytes)
        {
            return QuotaState.OverQuota;
        }
        var scaled = (UInt128)(ulong)committed * 100;
        if (scaled >= (UInt128)(ulong)limitBytes * (ulong)criticalPercent)
        {
            return QuotaState.Critical;
        }
        return scaled >= (UInt128)(ulong)limitBytes * (ulong)warningPercent ? QuotaState.Warning : QuotaState.Normal;
    }

    public static long Committed(long usedBytes, long reservedBytes)
    {
        var used = Math.Max(0, usedBytes);
        var reserved = Math.Max(0, reservedBytes);
        return used > long.MaxValue - reserved ? long.MaxValue : used + reserved;
    }
}

public sealed record QuotaAdmissionDecision(bool Allowed, string? DenialCode, QuotaState State)
{
    public const string QuotaExceededCode = "quota_exceeded";

    public static QuotaAdmissionDecision Decide(
        TenantEntitlement entitlement, QuotaPolicy policy, long usedBytes, long reservedBytes, long estimatedBytes)
    {
        ArgumentNullException.ThrowIfNull(entitlement);
        ArgumentNullException.ThrowIfNull(policy);
        var state = QuotaStateResolver.Resolve(entitlement.StorageLimit, policy.EnforcementMode, policy.WarningThresholdPercent, policy.CriticalThresholdPercent, usedBytes, reservedBytes);
        if (entitlement.DenialCode(EntitlementOperation.StartNewBackupRun) is { } subscriptionCode)
        {
            return new QuotaAdmissionDecision(false, subscriptionCode, state);
        }
        if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups || state == QuotaState.Unlimited)
        {
            return new QuotaAdmissionDecision(true, null, state);
        }
        var limit = entitlement.StorageLimit!.Value.Bytes!.Value;
        var committed = QuotaStateResolver.Committed(usedBytes, reservedBytes);
        var projected = committed > long.MaxValue - Math.Max(0, estimatedBytes) ? long.MaxValue : committed + Math.Max(0, estimatedBytes);
        return state == QuotaState.OverQuota || projected > limit
            ? new QuotaAdmissionDecision(false, QuotaExceededCode, state)
            : new QuotaAdmissionDecision(true, null, state);
    }
}

public sealed record TenantPlanSummary(string Name, bool IsSystem, string? SystemKey, DateTimeOffset? SubscriptionEndsAt);

public sealed record TenantQuotaStatus(
    TenantId TenantId, EntitlementStatus EntitlementStatus, long? LimitBytes, bool IsUnlimited, long UsedBytes, long ReservedBytes, long? RemainingBytes,
    QuotaState State, int WarningThresholdPercent, int CriticalThresholdPercent, QuotaAccountingMode AccountingMode, QuotaEnforcementMode EnforcementMode,
    QuotaPolicyId PolicyId, string PolicyKey, int PolicyVersion, DateTimeOffset UsageCalculatedAt, bool NewBackupsAllowed, string? DenialCode,
    QuotaScopeRule IncludedStorageScopes)
{
    public TenantPlanSummary? Plan { get; init; }

    public static TenantQuotaStatus Resolve(TenantEntitlement entitlement, QuotaPolicy policy, long usedBytes, long reservedBytes, DateTimeOffset calculatedAt)
    {
        var limit = entitlement.StorageLimit;
        var state = QuotaStateResolver.Resolve(limit, policy.EnforcementMode, policy.WarningThresholdPercent, policy.CriticalThresholdPercent, usedBytes, reservedBytes);
        var admission = QuotaAdmissionDecision.Decide(entitlement, policy, usedBytes, reservedBytes, 0);
        var limitBytes = limit is { IsUnlimited: false } ? limit.Value.Bytes : null;
        long? remaining = limitBytes is { } bytes ? Math.Max(0, bytes - QuotaStateResolver.Committed(usedBytes, reservedBytes)) : null;
        return new TenantQuotaStatus(
            entitlement.TenantId, entitlement.Status, limitBytes, limit is { IsUnlimited: true }, usedBytes, reservedBytes, remaining, state,
            policy.WarningThresholdPercent, policy.CriticalThresholdPercent, policy.AccountingMode, policy.EnforcementMode,
            policy.Id, policy.Key, policy.Version, calculatedAt, admission.Allowed, admission.DenialCode, policy.IncludedStorageScopes);
    }
}
