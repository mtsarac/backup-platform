using System.Text.Json.Serialization;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.ManagedService;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Quota;

namespace BackupPlatform.Api.Endpoints;

public sealed class QuotaScopeSelectorBody
{
    public string? Kind { get; init; }
    public List<string>? Values { get; init; }
}

public sealed class QuotaPolicyRequest
{
    public string? Key { get; init; }
    public string? Name { get; init; }
    public string? AccountingMode { get; init; }
    public List<QuotaScopeSelectorBody>? IncludedStorageScopes { get; init; }
    public string? EnforcementMode { get; init; }
    public int? WarningThresholdPercent { get; init; }
    public int? CriticalThresholdPercent { get; init; }
    public bool? Enabled { get; init; }
}

public sealed record QuotaPlanResponse(string Name, bool IsSystem, string? SystemKey, DateTimeOffset? SubscriptionEndsAt);

public sealed record QuotaScopeSelectorResponse(string Kind, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Values = null);

public sealed record TenantQuotaResponse(
    long? LimitBytes, bool Unlimited, long UsedBytes, long ReservedBytes, long? RemainingBytes,
    [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaState>))] QuotaState State,
    int WarningThreshold, int CriticalThreshold,
    [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaAccountingMode>))] QuotaAccountingMode AccountingMode,
    [property: JsonConverter(typeof(JsonStringEnumConverter<EntitlementStatus>))] EntitlementStatus SubscriptionStatus,
    bool NewBackupsAllowed, string? DenialCode,
    [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaEnforcementMode>))] QuotaEnforcementMode EnforcementMode,
    QuotaPlanResponse? Plan, IReadOnlyList<QuotaScopeSelectorResponse> IncludedStorageScopes, DateTimeOffset CalculatedAt);

public sealed record QuotaPolicyResponse(
    Guid PolicyId, string Key, string Name, int Version, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaAccountingMode>))] QuotaAccountingMode AccountingMode, IReadOnlyList<QuotaScopeSelectorResponse> IncludedStorageScopes,
    [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaEnforcementMode>))] QuotaEnforcementMode EnforcementMode, string FinitePackageBehavior, int WarningThresholdPercent, int CriticalThresholdPercent, bool Enabled, bool IsDefault,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record QuotaPolicyListResponse(IReadOnlyList<QuotaPolicyResponse> Items);

public sealed record QuotaPolicyUpdateResponse(QuotaPolicyResponse Policy, int TenantsRecalculated);

public sealed record QuotaPolicyReferenceResponse(Guid PolicyId, string Key, int Version);

public sealed record TenantStorageUsageResponse(
    Guid TenantId, long UsedBytes, long ReservedBytes, DateTimeOffset CalculatedAt, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaAccountingMode>))] QuotaAccountingMode AccountingMode, Guid PolicyId, string PolicyKey, int PolicyVersion, long Revision);

public sealed record UsageReconciliationResponse(
    Guid TenantId, bool Drifted, long? PreviousUsedBytes, long? PreviousReservedBytes, int? PreviousPolicyVersion,
    long UsedBytes, long ReservedBytes, Guid PolicyId, int PolicyVersion, int ReservationsReleased);

public sealed record PlatformTenantQuotaResponse(
    Guid TenantId, long? LimitBytes, bool Unlimited, long UsedBytes, long ReservedBytes, long? RemainingBytes, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaState>))] QuotaState State,
    int WarningThreshold, int CriticalThreshold, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaAccountingMode>))] QuotaAccountingMode AccountingMode, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaEnforcementMode>))] QuotaEnforcementMode EnforcementMode, [property: JsonConverter(typeof(JsonStringEnumConverter<EntitlementStatus>))] EntitlementStatus SubscriptionStatus,
    bool NewBackupsAllowed, string? DenialCode, QuotaPolicyReferenceResponse Policy, QuotaPlanResponse? Plan,
    IReadOnlyList<QuotaScopeSelectorResponse> IncludedStorageScopes, DateTimeOffset CalculatedAt);

public sealed record StorageUsageRowResponse(
    Guid TenantId, string TenantName, QuotaPlanResponse? Plan, [property: JsonConverter(typeof(JsonStringEnumConverter<EntitlementStatus>))] EntitlementStatus SubscriptionStatus, long? LimitBytes, bool Unlimited,
    long? UsedBytes, long? ReservedBytes, long? RemainingBytes, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaState>))] QuotaState? State, int WarningThreshold, int CriticalThreshold,
    [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaAccountingMode>))] QuotaAccountingMode AccountingMode, [property: JsonConverter(typeof(JsonStringEnumConverter<QuotaEnforcementMode>))] QuotaEnforcementMode EnforcementMode, bool NewBackupsAllowed, string? DenialCode, QuotaPolicyReferenceResponse Policy,
    bool HasUsage, bool UsageCurrent, DateTimeOffset? CalculatedAt);

public sealed record StorageUsageListResponse(
    IReadOnlyList<StorageUsageRowResponse> Items, long TotalCount, int Page, int PageSize, long SoldBytes, CentralVolumeCapacity CentralCapacity);

/// <summary>
/// Quota: PlatformAdmin-only policy and usage administration (never tenant-scoped, so a tenant Owner/Admin membership grants nothing there) and
/// one read-only tenant route that gives the tenant's own storage standing to any member of that tenant.
/// </summary>
public static class QuotaEndpoints
{
    public static IEndpointRouteBuilder MapQuotaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("/quota-policies", ListPoliciesAsync).Produces<QuotaPolicyListResponse>();
        platform.MapPost("/quota-policies", CreatePolicyAsync).Produces<QuotaPolicyResponse>(StatusCodes.Status201Created);
        platform.MapPut("/quota-policies/{policyId:guid}", UpdatePolicyAsync).Produces<QuotaPolicyUpdateResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/storage-usage", GetUsageAsync).Produces<TenantStorageUsageResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/quota", GetPlatformQuotaAsync).Produces<PlatformTenantQuotaResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/storage-usage/reconcile", ReconcileAsync).Produces<UsageReconciliationResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/storage-usage/rebuild", RebuildAsync).Produces<UsageReconciliationResponse>();
        platform.MapGet("/storage-usage", ListStorageUsageAsync).WithListQuery().Produces<StorageUsageListResponse>();

        var tenant = endpoints.MapTenantGroup();
        tenant.MapGet("/storage-quota", GetTenantQuotaAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<TenantQuotaResponse>();
        return endpoints;
    }

    private static async Task<IResult> ListPoliciesAsync(QuotaPolicyAdministrationService service, CancellationToken cancellationToken) =>
        Results.Ok(new QuotaPolicyListResponse((await service.ListAsync(cancellationToken)).Select(ToResponse).ToList()));

    private static Task<IResult> CreatePolicyAsync(
        QuotaPolicyRequest? request, ICurrentUser currentUser, QuotaPolicyAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.CreateAsync(
                request?.Key, request?.Name, request?.AccountingMode, Scopes(request), request?.EnforcementMode, request?.WarningThresholdPercent,
                request?.CriticalThresholdPercent, request?.Enabled, currentUser.UserId!, cancellationToken);
            return change.Outcome == ManagedServiceOutcome.Changed
                ? Results.Json(ToResponse(change.Value!.Policy), statusCode: StatusCodes.Status201Created)
                : Failure(change.Outcome, change.Code);
        });

    private static Task<IResult> UpdatePolicyAsync(
        Guid policyId, QuotaPolicyRequest? request, ICurrentUser currentUser, QuotaPolicyAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.UpdateAsync(
                new QuotaPolicyId(policyId), request?.Name, request?.AccountingMode, Scopes(request), request?.EnforcementMode, request?.WarningThresholdPercent,
                request?.CriticalThresholdPercent, request?.Enabled, currentUser.UserId!, cancellationToken);
            return change.Outcome is ManagedServiceOutcome.Changed or ManagedServiceOutcome.Unchanged
                ? Results.Ok(new QuotaPolicyUpdateResponse(ToResponse(change.Value!.Policy), change.Value.TenantsRecalculated))
                : Failure(change.Outcome, change.Code);
        });

    private static async Task<IResult> GetUsageAsync(Guid tenantId, IStorageUsageService usage, CancellationToken cancellationToken)
    {
        var view = await usage.GetUsageAsync(new TenantId(tenantId), cancellationToken);
        return view is null ? TenantNotFound() : Results.Ok(ToResponse(view));
    }

    private static async Task<IResult> ListStorageUsageAsync(
        string? quotaState, string? subscriptionStatus, [AsParameters] ListParams list, IStorageUsageService usage,
        CentralStorageCapacityClient centralCapacity, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!TryEnum<QuotaState>(quotaState, out var state))
        {
            return Results.BadRequest(new { error = "invalid_request", field = "quotaState", code = "invalid_value" });
        }
        if (!TryEnum<EntitlementStatus>(subscriptionStatus, out var status))
        {
            return Results.BadRequest(new { error = "invalid_request", field = "subscriptionStatus", code = "invalid_value" });
        }
        var result = await usage.ListStorageUsageAsync(new StorageUsageFilter(state, status), list.ToQuery(), time.GetUtcNow(), cancellationToken);
        var probed = centralCapacity.ProbeVolume();
        var central = probed.TotalBytes is > 0
            ? probed with
            {
                BackupBytes = result.CentralBackupBytes,
                Status = StorageCapacityStatus.Evaluate(probed.TotalBytes, result.CentralBackupBytes, null)
            }
            : probed with { BackupBytes = result.CentralBackupBytes };
        return Results.Ok(new StorageUsageListResponse(
            result.Items.Select(ToListItemResponse).ToList(), result.TotalCount, result.Page, result.PageSize, result.SoldBytes, central));
    }

    private static async Task<IResult> GetPlatformQuotaAsync(Guid tenantId, IStorageUsageService usage, TimeProvider time, CancellationToken cancellationToken)
    {
        var status = await usage.GetQuotaStatusAsync(new TenantId(tenantId), time.GetUtcNow(), cancellationToken);
        return status is null ? TenantNotFound() : Results.Ok(ToPlatformResponse(status));
    }

    private static async Task<IResult> ReconcileAsync(Guid tenantId, ICurrentUser currentUser, IStorageUsageService usage, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await usage.ReconcileAsync(new TenantId(tenantId), currentUser.UserId!, time.GetUtcNow(), cancellationToken);
        return result is null ? TenantNotFound() : Results.Ok(ToResponse(result));
    }

    private static async Task<IResult> RebuildAsync(Guid tenantId, ICurrentUser currentUser, IStorageUsageService usage, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await usage.RebuildAsync(new TenantId(tenantId), currentUser.UserId!, time.GetUtcNow(), cancellationToken);
        return result is null ? TenantNotFound() : Results.Ok(ToResponse(result));
    }

    private static async Task<IResult> GetTenantQuotaAsync(ITenantContext tenant, IStorageUsageService usage, TimeProvider time, CancellationToken cancellationToken)
    {
        var status = await usage.GetQuotaStatusAsync(tenant.TenantId!, time.GetUtcNow(), cancellationToken);
        return status is null ? Results.NotFound() : Results.Ok(ToTenantResponse(status));
    }

    private static IReadOnlyList<QuotaScopeSelectorRequest>? Scopes(QuotaPolicyRequest? request) =>
        request?.IncludedStorageScopes?.Select(scope => new QuotaScopeSelectorRequest(scope?.Kind, scope?.Values)).ToList();

    private static async Task<IResult> GuardAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (InvalidManagedServiceRequestException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
        }
    }

    private static IResult TenantNotFound() => Results.NotFound(new { error = "tenant_not_found" });

    private static IResult Failure(ManagedServiceOutcome outcome, string? code) => outcome switch
    {
        ManagedServiceOutcome.QuotaPolicyNotFound => Results.NotFound(new { error = "quota_policy_not_found" }),
        ManagedServiceOutcome.QuotaPolicyKeyTaken => Results.Conflict(new { error = "quota_policy_key_taken" }),
        ManagedServiceOutcome.InvalidTransition => Results.Conflict(new { error = code ?? "invalid_transition" }),
        ManagedServiceOutcome.ConcurrentUpdate => Results.Conflict(new { error = "concurrent_update" }),
        _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
    };

    private static QuotaPolicyResponse ToResponse(QuotaPolicyView policy) => new(
        policy.Id.Value, policy.Key, policy.Name, policy.Version, policy.AccountingMode, ScopesResponse(policy.IncludedStorageScopes), policy.EnforcementMode,
        "AllDestinationsHardLimit", policy.WarningThresholdPercent, policy.CriticalThresholdPercent, policy.Enabled, policy.IsDefault, policy.CreatedAt, policy.UpdatedAt);

    private static TenantStorageUsageResponse ToResponse(TenantStorageUsageView usage) => new(
        usage.TenantId.Value, usage.UsedBytes, usage.ReservedBytes, usage.CalculatedAt, usage.AccountingMode, usage.PolicyId.Value, usage.PolicyKey, usage.PolicyVersion, usage.Revision);

    private static UsageReconciliationResponse ToResponse(UsageReconciliation result) => new(
        result.TenantId.Value, result.Drifted, result.PreviousUsedBytes, result.PreviousReservedBytes, result.PreviousPolicyVersion,
        result.UsedBytes, result.ReservedBytes, result.PolicyId.Value, result.PolicyVersion, result.ReservationsReleased);

    private static TenantQuotaResponse ToTenantResponse(TenantQuotaStatus status) => new(
        status.LimitBytes, status.IsUnlimited, status.UsedBytes, status.ReservedBytes, status.RemainingBytes, status.State,
        status.WarningThresholdPercent, status.CriticalThresholdPercent, status.AccountingMode, status.EntitlementStatus,
        status.NewBackupsAllowed, status.DenialCode, status.EnforcementMode,
        status.Plan is null ? null : new QuotaPlanResponse(status.Plan.Name, status.Plan.IsSystem, status.Plan.SystemKey, status.Plan.SubscriptionEndsAt),
        status.IncludedStorageScopes.Selectors.Select(selector => selector.Kind == QuotaScopeKind.All
            ? new QuotaScopeSelectorResponse(QuotaScopeRule.KindName(selector.Kind))
            : new QuotaScopeSelectorResponse(QuotaScopeRule.KindName(selector.Kind), selector.Values)).ToList(),
        status.UsageCalculatedAt);

    private static PlatformTenantQuotaResponse ToPlatformResponse(TenantQuotaStatus status) => new(
        status.TenantId.Value, status.LimitBytes, status.IsUnlimited, status.UsedBytes, status.ReservedBytes, status.RemainingBytes, status.State,
        status.WarningThresholdPercent, status.CriticalThresholdPercent, status.AccountingMode, status.EnforcementMode, status.EntitlementStatus,
        status.NewBackupsAllowed, status.DenialCode, new QuotaPolicyReferenceResponse(status.PolicyId.Value, status.PolicyKey, status.PolicyVersion),
        PlanResponse(status.Plan), ScopesResponse(status.IncludedStorageScopes), status.UsageCalculatedAt);

    private static StorageUsageRowResponse ToListItemResponse(TenantStorageUsageListItem item) => new(
        item.TenantId.Value, item.TenantName, PlanResponse(item.Quota.Plan), item.Quota.EntitlementStatus, item.Quota.LimitBytes, item.Quota.IsUnlimited,
        item.HasUsage ? item.Quota.UsedBytes : null, item.HasUsage ? item.Quota.ReservedBytes : null, item.HasUsage ? item.Quota.RemainingBytes : null,
        item.HasUsage ? item.Quota.State : null, item.Quota.WarningThresholdPercent, item.Quota.CriticalThresholdPercent,
        item.Quota.AccountingMode, item.Quota.EnforcementMode, item.Quota.NewBackupsAllowed, item.Quota.DenialCode,
        new QuotaPolicyReferenceResponse(item.Quota.PolicyId.Value, item.Quota.PolicyKey, item.Quota.PolicyVersion),
        item.HasUsage, item.UsageCurrent, item.CalculatedAt);

    private static QuotaPlanResponse? PlanResponse(TenantPlanSummary? plan) => plan is null
        ? null
        : new QuotaPlanResponse(plan.Name, plan.IsSystem, plan.SystemKey, plan.SubscriptionEndsAt);

    private static IReadOnlyList<QuotaScopeSelectorResponse> ScopesResponse(QuotaScopeRule scopes) => scopes.Selectors.Select(selector => selector.Kind == QuotaScopeKind.All
        ? new QuotaScopeSelectorResponse(QuotaScopeRule.KindName(selector.Kind))
        : new QuotaScopeSelectorResponse(QuotaScopeRule.KindName(selector.Kind), selector.Values)).ToList();

    private static bool TryEnum<T>(string? text, out T? value) where T : struct, Enum
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        // By name only: numeric text such as "1" is not a name.
        foreach (var name in Enum.GetNames<T>())
        {
            if (string.Equals(name, text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                value = Enum.Parse<T>(name);
                return true;
            }
        }
        return false;
    }
}
