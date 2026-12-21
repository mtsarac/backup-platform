using BackupPlatform.Api.Monitoring;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;

namespace BackupPlatform.Api.Endpoints;

public static class PlatformAlertSettingsEndpoints
{
    public static IEndpointRouteBuilder MapPlatformAlertSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/platform/alert-settings").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        group.MapGet("", GetAsync).Produces<PlatformAlertSettingsView>();
        group.MapPut("", UpdateAsync).Produces<PlatformAlertSettingsView>();
        return endpoints;
    }

    private static async Task<IResult> GetAsync(PlatformAlertSettingsService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.GetAsync(cancellationToken));

    private static async Task<IResult> UpdateAsync(
        PlatformAlertSettingsCommand? command, ICurrentUser user, PlatformAlertSettingsService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        try
        {
            return Results.Ok(await service.UpdateAsync(command ?? new PlatformAlertSettingsCommand(null, null, null), actor, cancellationToken));
        }
        catch (ArgumentOutOfRangeException)
        {
            return Results.BadRequest(new { error = "invalid_value" });
        }
    }
}
