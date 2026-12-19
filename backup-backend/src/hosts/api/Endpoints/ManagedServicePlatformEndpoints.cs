using System.Text.Json;
using System.Text.Json.Serialization;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Identity;
using BackupPlatform.ManagedService;
using BackupPlatform.ManagedService.Administration;
using BackupPlatform.ManagedService.Plans;
using BackupPlatform.ManagedService.Subscriptions;

namespace BackupPlatform.Api.Endpoints;

public sealed class PlanRequest
{
    public string? Name { get; init; }
    public long? StorageLimitBytes { get; init; }
    public bool? Unlimited { get; init; }
    public string? QuotaPolicyReference { get; init; }
    public bool? Enabled { get; init; }
}

public sealed class PlanEnabledRequest
{
    public bool? Enabled { get; init; }
}

public sealed class StorageLimitOverrideRequest
{
    public string? Kind { get; init; }
    public long? Bytes { get; init; }
}

public sealed class AssignPlanRequest
{
    public Guid? PlanId { get; init; }
    public StorageLimitOverrideRequest? StorageLimitOverride { get; init; }
    public DateTimeOffset? EndsAt { get; init; }
}

public sealed class BackupDeletionPauseRequest
{
    public bool? Paused { get; init; }
}

public sealed class StorageLimitOverrideKindJsonConverter() : JsonStringEnumConverter<StorageLimitOverrideKind>(JsonNamingPolicy.CamelCase);

public sealed class EffectiveStorageLimitSourceJsonConverter() : JsonStringEnumConverter<EffectiveStorageLimitSource>(JsonNamingPolicy.CamelCase);

public sealed record PlanResponse(
    Guid PlanId, string Name, bool Enabled, long? StorageLimitBytes, string? QuotaPolicyReference, int PolicyConfigurationVersion,
    bool IsSystem, string? SystemKey, int TenantCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record StorageLimitOverrideResponse([property: JsonConverter(typeof(StorageLimitOverrideKindJsonConverter))] StorageLimitOverrideKind Kind, long? Bytes);

public sealed record EffectiveStorageLimitResponse(
    bool Unlimited, long? Bytes, [property: JsonConverter(typeof(EffectiveStorageLimitSourceJsonConverter))] EffectiveStorageLimitSource Source);

public sealed record SubscriptionResponse(
    Guid SubscriptionId, Guid TenantId, Guid PlanId, string PlanName, long? PlanStorageLimitBytes,
    [property: JsonConverter(typeof(JsonStringEnumConverter<SubscriptionStatus>))] SubscriptionStatus Status, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    StorageLimitOverrideResponse StorageLimitOverride, EffectiveStorageLimitResponse EffectiveStorageLimit, Guid? AssignedByUserId, string? AssignedByDisplayName,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record TenantSubscriptionResponse(Guid TenantId, SubscriptionResponse? Subscription);

public sealed record AssignSubscriptionResponse(string Outcome, SubscriptionResponse Subscription, Guid? PreviousSubscriptionId);

public static class ManagedServicePlatformEndpoints
{
    public static IEndpointRouteBuilder MapManagedServicePlatformEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("/plans", ListPlansAsync).WithListQuery().Produces<PagedResult<PlanResponse>>();
        platform.MapPost("/plans", CreatePlanAsync).Produces<PlanResponse>(StatusCodes.Status201Created);
        platform.MapPut("/plans/{planId:guid}", UpdatePlanAsync).Produces<PlanResponse>();
        platform.MapPut("/plans/{planId:guid}/enabled", SetPlanEnabledAsync).Produces<PlanResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/subscription", GetSubscriptionAsync).Produces<TenantSubscriptionResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/subscriptions", ListSubscriptionsAsync).WithListQuery().Produces<PagedResult<SubscriptionResponse>>();
        platform.MapPut("/tenants/{tenantId:guid}/subscription", AssignPlanAsync).Produces<AssignSubscriptionResponse>();
        platform.MapDelete("/tenants/{tenantId:guid}/subscription", RemoveSubscriptionAsync).Produces<SubscriptionResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/subscription/suspend", SuspendAsync).Produces<SubscriptionResponse>();
        platform.MapPost("/tenants/{tenantId:guid}/subscription/resume", ResumeAsync).Produces<SubscriptionResponse>();
        platform.MapPut("/tenants/{tenantId:guid}/subscription/storage-limit-override", SetOverrideAsync).Produces<SubscriptionResponse>();
        platform.MapGet("/tenants/{tenantId:guid}/backup-deletion", GetDeletionStateAsync);
        platform.MapPut("/tenants/{tenantId:guid}/backup-deletion", SetDeletionStateAsync);
        platform.MapGet("/tenants/{tenantId:guid}/backup-deletion-records", GetDeletionRecordsAsync);
        endpoints.MapTenantGroup().MapGet("/backup-deletion-records", GetTenantDeletionRecordsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        endpoints.MapTenantGroup().MapGet("/backup-deletion", GetTenantDeletionStateAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess);
        return endpoints;
    }

    private static async Task<IResult> GetDeletionRecordsAsync(Guid tenantId, IBackupDeletionStateStore store, CancellationToken cancellationToken) =>
        Results.Ok(new { items = await store.ListBackupDeletionRecordsAsync(new TenantId(tenantId), 200, cancellationToken) });

    private static async Task<IResult> GetTenantDeletionRecordsAsync(ITenantContext tenant, IBackupDeletionStateStore store, CancellationToken cancellationToken) =>
        Results.Ok(new { items = await store.ListBackupDeletionRecordsAsync(tenant.TenantId!, 200, cancellationToken) });

    private static async Task<IResult> GetDeletionStateAsync(Guid tenantId, IBackupDeletionStateStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        var state = await store.GetBackupDeletionStateAsync(new TenantId(tenantId), time.GetUtcNow(), cancellationToken);
        return state is null ? Results.NotFound() : Results.Ok(state);
    }

    private static async Task<IResult> GetTenantDeletionStateAsync(ITenantContext tenant, IBackupDeletionStateStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        var state = await store.GetBackupDeletionStateAsync(tenant.TenantId!, time.GetUtcNow(), cancellationToken);
        return state is null ? Results.NotFound() : Results.Ok(state);
    }

    private static async Task<IResult> SetDeletionStateAsync(Guid tenantId, BackupDeletionPauseRequest? request, ICurrentUser user, IBackupDeletionStateStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        if (request?.Paused is not { } paused) return Results.BadRequest(new { error = "invalid_request", field = "paused", code = "required" });
        var state = await store.SetBackupDeletionPausedAsync(new TenantId(tenantId), paused, user.UserId!, time.GetUtcNow(), cancellationToken);
        return state is null ? Results.NotFound() : Results.Ok(state);
    }

    private static async Task<IResult> ListPlansAsync(
        bool? enabled, [AsParameters] ListParams list, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        Results.Ok(Page(await service.ListPlansAsync(enabled, list.ToQuery(), cancellationToken), ToResponse));

    private static Task<IResult> CreatePlanAsync(
        PlanRequest? request, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.CreatePlanAsync(
                request?.Name, request?.StorageLimitBytes, request?.Unlimited, request?.QuotaPolicyReference, request?.Enabled, currentUser.UserId!, cancellationToken);
            return change.Outcome == ManagedServiceOutcome.Changed
                ? Results.Json(ToResponse(change.Value!), statusCode: StatusCodes.Status201Created)
                : Failure(change.Outcome, change.Code);
        });

    private static Task<IResult> UpdatePlanAsync(
        Guid planId, PlanRequest? request, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.UpdatePlanAsync(
                new PlanId(planId), request?.Name, request?.StorageLimitBytes, request?.Unlimited, request?.QuotaPolicyReference, currentUser.UserId!, cancellationToken);
            return IsSuccess(change.Outcome) ? Results.Ok(ToResponse(change.Value!)) : Failure(change.Outcome, change.Code);
        });

    private static Task<IResult> SetPlanEnabledAsync(
        Guid planId, PlanEnabledRequest? request, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.SetPlanEnabledAsync(new PlanId(planId), request?.Enabled, currentUser.UserId!, cancellationToken);
            return IsSuccess(change.Outcome) ? Results.Ok(ToResponse(change.Value!)) : Failure(change.Outcome, change.Code);
        });

    private static async Task<IResult> GetSubscriptionAsync(Guid tenantId, ManagedServiceAdministrationService service, CancellationToken cancellationToken)
    {
        var state = await service.GetSubscriptionAsync(new TenantId(tenantId), cancellationToken);
        return state is null
            ? Failure(ManagedServiceOutcome.TenantNotFound, null)
            : Results.Ok(new TenantSubscriptionResponse(state.TenantId.Value, state.Subscription is null ? null : ToResponse(state.Subscription)));
    }

    private static async Task<IResult> ListSubscriptionsAsync(
        Guid tenantId, string? status, [AsParameters] ListParams list, ManagedServiceAdministrationService service, CancellationToken cancellationToken)
    {
        SubscriptionStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<SubscriptionStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed)) return Results.BadRequest(new { error = "invalid_request", field = "status", code = "invalid_value" });
            statusFilter = parsed;
        }
        var result = await service.ListSubscriptionsAsync(new TenantId(tenantId), list.ToQuery(), statusFilter, cancellationToken);
        return result is null ? Failure(ManagedServiceOutcome.TenantNotFound, null) : Results.Ok(Page(result, ToResponse));
    }

    private static Task<IResult> AssignPlanAsync(
        Guid tenantId, AssignPlanRequest? request, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.AssignPlanAsync(
                new TenantId(tenantId), request?.PlanId, request?.StorageLimitOverride?.Kind, request?.StorageLimitOverride?.Bytes, request?.EndsAt,
                currentUser.UserId!, cancellationToken);
            if (change.Outcome != ManagedServiceOutcome.Changed)
            {
                return Failure(change.Outcome, change.Code);
            }
            var assignment = change.Value!;
            return Results.Ok(new AssignSubscriptionResponse(
                assignment.SupersededSubscriptionId is null ? "assigned" : "changed", ToResponse(assignment.Subscription), assignment.SupersededSubscriptionId?.Value));
        });

    private static Task<IResult> RemoveSubscriptionAsync(
        Guid tenantId, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.RemoveAsync(new TenantId(tenantId), currentUser.UserId!, cancellationToken);
            return IsSuccess(change.Outcome) ? Results.Ok(ToResponse(change.Value!)) : Failure(change.Outcome, change.Code);
        });

    private static Task<IResult> SuspendAsync(
        Guid tenantId, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.SuspendAsync(new TenantId(tenantId), currentUser.UserId!, cancellationToken);
            return IsSuccess(change.Outcome) ? Results.Ok(ToResponse(change.Value!)) : Failure(change.Outcome, change.Code);
        });

    private static Task<IResult> ResumeAsync(
        Guid tenantId, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.ResumeAsync(new TenantId(tenantId), currentUser.UserId!, cancellationToken);
            return IsSuccess(change.Outcome) ? Results.Ok(ToResponse(change.Value!)) : Failure(change.Outcome, change.Code);
        });

    private static Task<IResult> SetOverrideAsync(
        Guid tenantId, StorageLimitOverrideRequest? request, ICurrentUser currentUser, ManagedServiceAdministrationService service, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var change = await service.SetStorageLimitOverrideAsync(new TenantId(tenantId), request?.Kind, request?.Bytes, currentUser.UserId!, cancellationToken);
            return IsSuccess(change.Outcome) ? Results.Ok(ToResponse(change.Value!)) : Failure(change.Outcome, change.Code);
        });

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

    private static bool IsSuccess(ManagedServiceOutcome outcome) => outcome is ManagedServiceOutcome.Changed or ManagedServiceOutcome.Unchanged;

    private static IResult Failure(ManagedServiceOutcome outcome, string? code) => outcome switch
    {
        ManagedServiceOutcome.TenantNotFound => Results.NotFound(new { error = "tenant_not_found" }),
        ManagedServiceOutcome.PlanNotFound => Results.NotFound(new { error = "plan_not_found" }),
        ManagedServiceOutcome.SubscriptionNotFound => Results.NotFound(new { error = "subscription_not_found" }),
        ManagedServiceOutcome.PlanNameTaken => Results.Conflict(new { error = "plan_name_taken" }),
        ManagedServiceOutcome.PlanDisabled => Results.Conflict(new { error = "plan_disabled" }),
        ManagedServiceOutcome.SystemPlanImmutable => Results.Conflict(new { error = "system_plan_immutable" }),
        ManagedServiceOutcome.PlanAlreadyAssigned => Results.Conflict(new { error = "plan_already_assigned" }),
        ManagedServiceOutcome.InvalidTransition => Results.Conflict(new { error = code ?? "invalid_transition" }),
        ManagedServiceOutcome.ConcurrentUpdate => Results.Conflict(new { error = "concurrent_update" }),
        ManagedServiceOutcome.QuotaPolicyNotFound => Results.NotFound(new { error = "quota_policy_not_found" }),
        ManagedServiceOutcome.QuotaPolicyDisabled => Results.Conflict(new { error = "quota_policy_disabled" }),
        _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
    };

    private static PagedResult<TResult> Page<TSource, TResult>(PagedResult<TSource> result, Func<TSource, TResult> map) =>
        new(result.Items.Select(map).ToList(), result.TotalCount, result.Page, result.PageSize);

    private static PlanResponse ToResponse(PlanView plan) => new(
        plan.PlanId.Value, plan.Name, plan.Enabled, plan.StorageLimitBytes, plan.QuotaPolicyReference, plan.PolicyConfigurationVersion,
        plan.IsSystem, plan.SystemKey, plan.TenantCount, plan.CreatedAt, plan.UpdatedAt);

    private static SubscriptionResponse ToResponse(SubscriptionView subscription) => new(
        subscription.SubscriptionId.Value, subscription.TenantId.Value, subscription.PlanId.Value, subscription.PlanName, subscription.PlanStorageLimitBytes,
        subscription.Status, subscription.StartsAt, subscription.EndsAt,
        new StorageLimitOverrideResponse(subscription.StorageLimitOverride.Kind, subscription.StorageLimitOverride.Bytes),
        new EffectiveStorageLimitResponse(subscription.EffectiveStorageLimit.IsUnlimited, subscription.EffectiveStorageLimit.Bytes, subscription.EffectiveStorageLimit.Source),
        subscription.AssignedByUserId?.Value, subscription.AssignedByDisplayName, subscription.CreatedAt, subscription.UpdatedAt);
}
