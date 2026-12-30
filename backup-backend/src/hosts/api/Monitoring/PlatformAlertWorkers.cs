using BackupPlatform.Domain.Monitoring;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Api.Monitoring;

public sealed class PlatformAlertSweepWorker(
    IServiceScopeFactory scopes, MonitoringOptions options, TimeProvider time, ILogger<PlatformAlertSweepWorker> logger) : BackgroundService
{
    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;
    private int _missedSweeps;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.AlertsEnabled
            ? PeriodicLoop.RunAsync(options.SweepInterval, time, logger, "The platform alert sweep failed; it runs again on its next tick.", token => RunOnceAsync(token), stoppingToken)
            : Task.CompletedTask;

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<PlatformAlertService>();
        var written = await service.SweepAsync(cancellationToken);
        if (written is null)
        {
            _missedSweeps++;
            if (_missedSweeps == 3) logger.LogWarning("The platform alert sweep was skipped three times because another instance holds the lock.");
        }
        else
        {
            _missedSweeps = 0;
        }
        var now = time.GetUtcNow();
        if (now >= _nextPrune)
        {
            _nextPrune = now.AddHours(1);
            var removed = await service.PruneAsync(now, cancellationToken);
            if (removed > 0) logger.LogInformation("Removed {Count} platform alert rows past retention.", removed);
        }
        return written ?? 0;
    }
}

public sealed class PlatformAlertDeliveryWorker(
    IServiceScopeFactory scopes, MonitoringOptions options, string transport, ILogger<PlatformAlertDeliveryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.AlertsEnabled
            ? PeriodicLoop.RunAsync(PollInterval, TimeProvider.System, logger, $"The platform alert delivery pass for {transport} failed; it runs again on its next tick.", token => RunOnceAsync(token), stoppingToken)
            : Task.CompletedTask;

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformAlertDeliveryProcessor>()
            .ProcessTransportAsync($"api-{Environment.MachineName}-{Guid.NewGuid():N}", transport, cancellationToken);
    }
}
