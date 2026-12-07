using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Tenancy;
using System.Text.Json.Serialization;

namespace BackupPlatform.Api.Endpoints;

public sealed record UserProfileResponse(
    Guid UserId, string DisplayName, [property: JsonConverter(typeof(JsonStringEnumConverter<UserRole>))] UserRole Role, bool IsPlatformAdmin)
{
    public static UserProfileResponse From(UserProfile profile) => new(profile.UserId.Value, profile.DisplayName, profile.Role, profile.Role == UserRole.PlatformAdmin);
}

public sealed record TenantMembershipResponse(Guid TenantId, string Name);

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/me", GetCurrentUserAsync).RequireAuthorization().Produces<UserProfileResponse>();
        endpoints.MapGet("/api/me/tenants", GetTenantsAsync).RequireAuthorization().Produces<TenantMembershipResponse[]>();
        endpoints.MapTenantGroup().MapGet("/context", GetTenantContext).Produces<TenantMembershipResponse>();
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

}
