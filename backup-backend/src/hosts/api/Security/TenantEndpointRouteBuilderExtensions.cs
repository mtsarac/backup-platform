using Microsoft.AspNetCore.Routing;

namespace BackupPlatform.Api.Security;

public static class TenantEndpointRouteBuilderExtensions
{
    public static RouteGroupBuilder MapTenantGroup(this IEndpointRouteBuilder endpoints, string path = "") =>
        endpoints.MapGroup("/api/tenants/{tenantId:guid}" + path)
            .WithMetadata(new TenantScopedEndpoint())
            .RequireAuthorization(AuthorizationPolicies.TenantAccess);
}
