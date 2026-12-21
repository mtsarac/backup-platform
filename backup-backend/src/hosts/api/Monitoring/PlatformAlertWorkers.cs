using Microsoft.Extensions.Logging;

namespace BackupPlatform.Api.Monitoring;

public sealed class PlatformAlertSweepWorker(
    IServiceScopeFactory scopes, MonitoringOptions options, TimeProvider time, ILogger<PlatformAlertSweepWorker> logger) : BackgroundService
{
    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.AlertsEnabled) return;
        using var timer = new PeriodicTimer(options.SweepInterval, time);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError("The platform alert sweep failed ({ExceptionType}); it runs again on its next tick.", exception.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<PlatformAlertService>();
        var written = await service.SweepAsync(cancellationToken);
        var now = time.GetUtcNow();
        if (now >= _nextPrune)
        {
            _nextPrune = now.AddHours(1);
            var removed = await service.PruneAsync(now, cancellationToken);
            if (removed > 0) logger.LogInformation("Removed {Count} platform alert rows past retention.", removed);
        }
        return written;
    }
}

public sealed class PlatformAlertDeliveryWorker(
    IServiceScopeFactory scopes, MonitoringOptions options, ILogger<PlatformAlertDeliveryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.AlertsEnabled) return;
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError("The platform alert delivery pass failed ({ExceptionType}); it runs again on its next tick.", exception.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformAlertDeliveryProcessor>()
            .ProcessAsync($"api-{Environment.MachineName}-{Guid.NewGuid():N}", cancellationToken);
    }
}
