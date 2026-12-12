using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Identity;
using System.Text.Json.Serialization;

namespace BackupPlatform.Api.Endpoints;

public sealed record UserProfileResponse(
    Guid UserId, string DisplayName, [property: JsonConverter(typeof(JsonStringEnumConverter<UserRole>))] UserRole Role, bool IsPlatformAdmin)
{
    public static UserProfileResponse From(UserProfile profile) => new(profile.UserId.Value, profile.DisplayName, profile.Role, profile.Role == UserRole.PlatformAdmin);
}

public sealed record TenantMembershipResponse(Guid TenantId, string Name);

public sealed record AccountDeletionResponse(bool Requested, DateTimeOffset? RequestedAt, DateTimeOffset? DeleteAfter)
{
    public static AccountDeletionResponse From(AccountDeletionStatus? status) =>
        status is null ? new(false, null, null) : new(true, status.RequestedAt, status.DeleteAfter);
}

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/me", GetCurrentUserAsync).RequireAuthorization().Produces<UserProfileResponse>();
        endpoints.MapGet("/api/me/tenants", GetTenantsAsync).RequireAuthorization().Produces<TenantMembershipResponse[]>();
        endpoints.MapTenantGroup().MapGet("/context", GetTenantContext).Produces<TenantMembershipResponse>();
        var me = endpoints.MapGroup("/api/me").RequireAuthorization();
        me.MapGet("/deletion", GetAccountDeletionAsync).Produces<AccountDeletionResponse>();
        me.MapPost("/deletion", RequestAccountDeletionAsync).Produces<AccountDeletionResponse>(StatusCodes.Status202Accepted);
        me.MapDelete("/deletion", CancelAccountDeletionAsync);
        return endpoints;
    }

    private static async Task<IResult> GetCurrentUserAsync(ICurrentUser currentUser, IUserAccessStore userAccessStore, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId) return Results.Unauthorized();
        var profile = await userAccessStore.GetUserAsync(userId, cancellationToken);
        return profile is null
            ? Results.Unauthorized()
            : Results.Ok(UserProfileResponse.From(profile));
    }

    private static async Task<IResult> GetTenantsAsync(ICurrentUser currentUser, IUserAccessStore userAccessStore, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId) return Results.Unauthorized();
        var memberships = await userAccessStore.ListTenantsAsync(userId, cancellationToken);
        return Results.Ok(memberships.Select(membership => new TenantMembershipResponse(membership.TenantId.Value, membership.Name)));
    }

    private static IResult GetTenantContext(ITenantContext tenantContext)
    {
        if (tenantContext is not ResolvedTenantContext resolved) return Results.NotFound(new { error = "tenant_not_found" });
        var membership = resolved.Membership;
        return Results.Ok(new TenantMembershipResponse(membership.TenantId.Value, membership.Name));
    }

    private static async Task<IResult> GetAccountDeletionAsync(ICurrentUser currentUser, IIdentityStore store, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId) return Results.Unauthorized();
        return Results.Ok(AccountDeletionResponse.From(await store.GetAccountDeletionAsync(userId, cancellationToken)));
    }

    private static async Task<IResult> RequestAccountDeletionAsync(ICurrentUser currentUser, IIdentityStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId) return Results.Unauthorized();
        var now = time.GetUtcNow();
        var outcome = await store.RequestAccountDeletionAsync(userId, now, cancellationToken);
        return outcome switch
        {
            AccountDeletionRequestOutcome.NotFound => Results.Unauthorized(),
            AccountDeletionRequestOutcome.LastTenantAdmin => Results.Conflict(new { error = "last_tenant_admin" }),
            AccountDeletionRequestOutcome.LastPlatformAdmin => Results.Conflict(new { error = "last_platform_admin" }),
            AccountDeletionRequestOutcome.AlreadyRequested => Results.Ok(AccountDeletionResponse.From(await store.GetAccountDeletionAsync(userId, cancellationToken))),
            _ => Results.Accepted(value: AccountDeletionResponse.From(new AccountDeletionStatus(now, now.AddDays(AccountDeletionPolicy.GraceDays))))
        };
    }

    private static async Task<IResult> CancelAccountDeletionAsync(ICurrentUser currentUser, IIdentityStore store, TimeProvider time, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId) return Results.Unauthorized();
        return await store.CancelAccountDeletionAsync(userId, userId, time.GetUtcNow(), cancellationToken)
            ? Results.NoContent()
            : Results.NotFound(new { error = "deletion_not_requested" });
    }

}
