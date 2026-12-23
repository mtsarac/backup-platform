using BackupPlatform.Application.Observability;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Metrics;

namespace BackupPlatform.Api.Observability;

public static class MetricsServiceCollectionExtensions
{
    private static readonly string[] ServerTagKeys = ["http.request.method", "http.route", "http.response.status_code"];
    private static readonly string[] ClientTagKeys = ["http.request.method", "http.response.status_code", "url.scheme"];
    public static IReadOnlyList<string> ExportedMeters { get; } =
    [
        PlatformMetrics.MeterName,
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Authentication",
        "Microsoft.AspNetCore.Authorization",
        "Microsoft.AspNetCore.RateLimiting",
        "Microsoft.AspNetCore.Routing",
        "System.Net.Http",
        "System.Runtime"
    ];

    public static IServiceCollection AddPlatformMetrics(this IServiceCollection services)
    {
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection(MetricsOptions.SectionName).Get<MetricsOptions>() ?? new MetricsOptions();
            if (string.IsNullOrWhiteSpace(options.Listener)) options.Listener = null;
            if (string.IsNullOrWhiteSpace(options.Token)) options.Token = null;
            options.ThrowIfInvalid();
            return options;
        });
        services.AddSingleton<PlatformMetrics>();
        services.AddSingleton<HeartbeatAgeGauges>();
        services.AddOpenTelemetry().WithMetrics(metrics =>
        {
            MetricsServiceCollectionExtensions.ConfigurePlatformMetrics(metrics);
            metrics.AddAspNetCoreInstrumentation();
            metrics.AddHttpClientInstrumentation();
            metrics.AddRuntimeInstrumentation();
            metrics.AddPrometheusExporter();
        });
        return services;
    }

    internal static void ConfigurePlatformMetrics(MeterProviderBuilder metrics)
    {
        foreach (var meter in ExportedMeters) metrics.AddMeter(meter);
        metrics.AddView(instrument => new MetricStreamConfiguration
        {
            TagKeys = instrument.Name.StartsWith("http.server", StringComparison.Ordinal) ? ServerTagKeys
                : instrument.Name.StartsWith("http.client", StringComparison.Ordinal) ? ClientTagKeys
                : null
        });
    }
}
