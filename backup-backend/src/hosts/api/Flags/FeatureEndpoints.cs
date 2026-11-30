using BackupPlatform.Contracts.Flags;
using BackupPlatform.Api.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Api.Flags;

public static class FeatureEndpoints
{
    /// <summary>Evaluated once at startup: a disabled feature's routes are never registered, so they answer 404.</summary>
    public static bool IsFeatureEnabled(this IEndpointRouteBuilder endpoints, Feature feature) =>
        endpoints.ServiceProvider.GetRequiredService<FeatureFlags>().IsEnabled(feature);

    public static IEndpointRouteBuilder MapFeatureEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/features", (FeatureFlags flags) => Features.All.ToDictionary(feature => feature.Key, flags.IsEnabled)).AllowAnonymous();
        endpoints.MapGet("/api/readiness", (BackupStorageOptions options) =>
        {
            try
            {
                options.Central?.CreateGuard()?.EnsureMounted();
                return Results.Ok(new { status = "ok" });
            }
            catch (StorageException)
            {
                return Results.Json(new { status = "degraded", reason = "central_mount_unavailable" }, statusCode: 503);
            }
        }).AllowAnonymous();
        return endpoints;
    }
}
