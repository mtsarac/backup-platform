using BackupPlatform.Api.Monitoring;
using BackupPlatform.Api.Security;

namespace BackupPlatform.Api.Endpoints;

public static class PlatformSystemStatusEndpoints
{
    public static IEndpointRouteBuilder MapPlatformSystemStatusEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/platform")
            .RequireAuthorization(AuthorizationPolicies.PlatformAdmin)
            .MapGet("/system-status", GetAsync)
            .Produces<SystemStatusResponse>();
        return endpoints;
    }

    private static async Task<IResult> GetAsync(SystemStatusService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.GetAsync(cancellationToken));
}
