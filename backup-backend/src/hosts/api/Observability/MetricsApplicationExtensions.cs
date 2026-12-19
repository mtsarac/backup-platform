using BackupPlatform.Application.Observability;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;

namespace BackupPlatform.Api.Observability;

public static class MetricsApplicationExtensions
{
    public static async Task UsePlatformMetricsAsync(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<MetricsOptions>();
        app.MapGet(MetricsOptions.MetricsPath, static () => Results.NotFound()).AllowAnonymous().ExcludeFromDescription();
        if (!options.Enabled) return;
        app.Services.GetRequiredService<HeartbeatAgeGauges>().Register(app.Services.GetRequiredService<PlatformMetrics>());
        if (options.Listener is null)
        {
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments(MetricsOptions.MetricsPath, StringComparison.OrdinalIgnoreCase)
                    && !options.IsAuthorized(context.Request.Headers.Authorization.ToString()))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    return;
                }
                await next(context);
            });
            app.UseOpenTelemetryPrometheusScrapingEndpoint(MetricsOptions.MetricsPath);
            return;
        }
        await StartIsolatedListenerAsync(app, options);
    }

    private static async Task StartIsolatedListenerAsync(WebApplication app, MetricsOptions options)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = app.Environment.EnvironmentName });
        builder.WebHost.UseUrls(options.Listener!);
        builder.Services.AddOpenTelemetry().WithMetrics(metrics =>
        {
            metrics.AddPrometheusExporter();
            foreach (var meter in MetricsServiceCollectionExtensions.ExportedMeters) metrics.AddMeter(meter);
        });
        var metrics = builder.Build();
        metrics.UseOpenTelemetryPrometheusScrapingEndpoint();
        await metrics.StartAsync();
        app.Lifetime.ApplicationStopping.Register(() => metrics.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
        app.Lifetime.ApplicationStopped.Register(() => metrics.DisposeAsync().AsTask().GetAwaiter().GetResult());
    }
}
