using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.ManagedService.Entitlement;

namespace BackupPlatform.ManagedService.Quota;

public sealed record QuotaPolicyView(
    QuotaPolicyId Id, string Key, string Name, int Version, QuotaAccountingMode AccountingMode, QuotaScopeRule IncludedStorageScopes,
    QuotaEnforcementMode EnforcementMode, int WarningThresholdPercent, int CriticalThresholdPercent, bool Enabled, bool IsDefault,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static QuotaPolicyView From(QuotaPolicy policy) => new(
        policy.Id, policy.Key, policy.Name, policy.Version, policy.AccountingMode, policy.IncludedStorageScopes, policy.EnforcementMode,
        policy.WarningThresholdPercent, policy.CriticalThresholdPercent, policy.Enabled, policy.IsDefault, policy.CreatedAt, policy.UpdatedAt);
}

public sealed record TenantStorageUsageView(
    TenantId TenantId, long UsedBytes, long ReservedBytes, DateTimeOffset CalculatedAt, QuotaAccountingMode AccountingMode,
    QuotaPolicyId PolicyId, string PolicyKey, int PolicyVersion, long Revision);

public sealed record UsageReconciliation(
    TenantId TenantId, bool Drifted, long? PreviousUsedBytes, long? PreviousReservedBytes, int? PreviousPolicyVersion,
    long UsedBytes, long ReservedBytes, QuotaPolicyId PolicyId, int PolicyVersion, int ReservationsReleased);

public sealed record StorageUsageFilter(QuotaState? State, EntitlementStatus? SubscriptionStatus, bool NeedsAttention = false);

public sealed record TenantStorageUsageListItem(
    TenantId TenantId, string TenantName, TenantQuotaStatus Quota, bool HasUsage, bool UsageCurrent, DateTimeOffset? CalculatedAt);

public sealed record StorageUsageMaintenanceReport(
    int ReservationsExpired, int ProjectionsInitialized, int ProjectionsReconciled, int DriftCorrected, IReadOnlyList<Exception> Errors);

public sealed record StorageUsageListResult(
    IReadOnlyList<TenantStorageUsageListItem> Items, long TotalCount, int Page, int PageSize, long SoldBytes, long CentralBackupBytes);

public interface IStorageUsageService
{
    Task<TenantStorageUsageView?> GetUsageAsync(TenantId tenantId, CancellationToken cancellationToken);

    Task<StorageUsageListResult> ListStorageUsageAsync(
        StorageUsageFilter filter, ListQuery query, DateTimeOffset now, CancellationToken cancellationToken);

    Task<TenantQuotaStatus?> GetQuotaStatusAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);

    Task<UsageReconciliation?> ReconcileAsync(TenantId tenantId, UserId? actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<UsageReconciliation?> RebuildAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<StorageUsageMaintenanceReport> RunMaintenanceAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed record QuotaPolicyChange(QuotaPolicyView Policy, int TenantsRecalculated);

public interface IQuotaPolicyStore
{
    Task<IReadOnlyList<QuotaPolicyView>> ListAsync(CancellationToken cancellationToken);

    Task<Administration.ManagedServiceChange<QuotaPolicyChange>> CreateAsync(QuotaPolicy policy, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<Administration.ManagedServiceChange<QuotaPolicyChange>> UpdateAsync(
        QuotaPolicyId id, QuotaPolicyValues values, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed record QuotaPolicyValues(
    string Name, QuotaAccountingMode AccountingMode, QuotaScopeRule IncludedStorageScopes, QuotaEnforcementMode EnforcementMode,
    int WarningThresholdPercent, int CriticalThresholdPercent, bool Enabled);

public sealed record QuotaScopeSelectorRequest(string? Kind, IReadOnlyList<string>? Values);

public sealed class QuotaPolicyAdministrationService(IQuotaPolicyStore store, TimeProvider timeProvider)
{
    public Task<IReadOnlyList<QuotaPolicyView>> ListAsync(CancellationToken cancellationToken) => store.ListAsync(cancellationToken);

    public Task<Administration.ManagedServiceChange<QuotaPolicyChange>> CreateAsync(
        string? key, string? name, string? accountingMode, IReadOnlyList<QuotaScopeSelectorRequest>? scopes, string? enforcementMode,
        int? warningThresholdPercent, int? criticalThresholdPercent, bool? enabled, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = timeProvider.GetUtcNow();
        var policy = new QuotaPolicy(
            QuotaPolicyId.New(), key ?? string.Empty, name ?? string.Empty, ParseEnum<QuotaAccountingMode>(accountingMode, "accountingMode"),
            ParseScopes(scopes), ParseEnum<QuotaEnforcementMode>(enforcementMode, "enforcementMode"),
            Required(warningThresholdPercent, "warningThresholdPercent"), Required(criticalThresholdPercent, "criticalThresholdPercent"), enabled ?? true, now);
        return store.CreateAsync(policy, actor, now, cancellationToken);
    }

    public Task<Administration.ManagedServiceChange<QuotaPolicyChange>> UpdateAsync(
        QuotaPolicyId id, string? name, string? accountingMode, IReadOnlyList<QuotaScopeSelectorRequest>? scopes, string? enforcementMode,
        int? warningThresholdPercent, int? criticalThresholdPercent, bool? enabled, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(actor);
        var (display, _) = ManagedServiceValidation.PolicyName(name);
        var (warning, critical) = QuotaPolicy.Thresholds(Required(warningThresholdPercent, "warningThresholdPercent"), Required(criticalThresholdPercent, "criticalThresholdPercent"));
        var values = new QuotaPolicyValues(
            display, ParseEnum<QuotaAccountingMode>(accountingMode, "accountingMode"), ParseScopes(scopes),
            ParseEnum<QuotaEnforcementMode>(enforcementMode, "enforcementMode"), warning, critical, Required(enabled, "enabled"));
        return store.UpdateAsync(id, values, actor, timeProvider.GetUtcNow(), cancellationToken);
    }

    private static QuotaScopeRule ParseScopes(IReadOnlyList<QuotaScopeSelectorRequest>? scopes) =>
        QuotaScopeRule.Create((scopes ?? []).Select(scope => new QuotaScopeSelector(QuotaScopeRule.ParseKind(scope?.Kind), scope?.Values ?? [])));

    private static T Required<T>(T? value, string field) where T : struct =>
        value ?? throw new InvalidManagedServiceRequestException(field, "required");

    private static T ParseEnum<T>(string? value, string field) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidManagedServiceRequestException(field, "required");
        }
        foreach (var name in Enum.GetNames<T>())
        {
            if (string.Equals(name, value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return Enum.Parse<T>(name);
            }
        }
        throw new InvalidManagedServiceRequestException(field, "invalid_value");
    }
}
