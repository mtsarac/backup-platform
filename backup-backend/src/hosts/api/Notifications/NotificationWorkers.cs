using BackupPlatform.Notifications;

namespace BackupPlatform.Api.Notifications;

public sealed class NotificationDetectionWorker(IServiceScopeFactory scopes, NotificationOptions options, TimeProvider time, ILogger<NotificationDetectionWorker> logger) : BackgroundService
{
    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(options.SweepInterval, time);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError("The notification sweep failed ({ExceptionType}); it runs again on its next tick.", exception.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var events = await scope.ServiceProvider.GetRequiredService<NotificationEngine>().SweepAsync(cancellationToken);
        var now = time.GetUtcNow();
        if (now >= _nextPrune)
        {
            _nextPrune = now.AddHours(1);
            var store = scope.ServiceProvider.GetRequiredService<INotificationStore>();
            var days = await store.GetHistoryRetentionDaysAsync(cancellationToken);
            var removed = await store.PruneAsync(now.AddDays(-days), cancellationToken);
            if (removed > 0) logger.LogInformation("Removed {Count} notification events past the {Days}-day retention.", removed, days);
        }
        return events;
    }
}

public sealed class NotificationDeliveryWorker(IServiceScopeFactory scopes, NotificationOptions options, TimeProvider time, ILogger<NotificationDeliveryWorker> logger) : BackgroundService
{

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(options.DeliveryPollInterval, time);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError("The notification delivery pass failed ({ExceptionType}); it runs again on its next tick.", exception.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        int claimed;
        do
        {
            await using var scope = scopes.CreateAsyncScope();
            claimed = await scope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>().ProcessAsync($"{Environment.MachineName}-{Guid.NewGuid():N}", cancellationToken);
            total += claimed;
        }
        while (claimed >= options.DeliveryBatchSize);
        return total;
    }
}
