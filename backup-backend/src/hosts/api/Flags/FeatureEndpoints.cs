using BackupPlatform.Contracts.Flags;

namespace BackupPlatform.Api.Flags;

public static class FeatureEndpoints
{
    public static bool IsFeatureEnabled(this IEndpointRouteBuilder endpoints, Feature feature) =>
        endpoints.ServiceProvider.GetRequiredService<FeatureFlags>().IsEnabled(feature);

    public static IEndpointRouteBuilder MapFeatureEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/features", (FeatureFlags flags) => Features.All.ToDictionary(feature => feature.Key, flags.IsEnabled)).AllowAnonymous();
        return endpoints;
    }
}
