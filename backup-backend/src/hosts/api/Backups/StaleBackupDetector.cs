using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Backups;

public sealed class StaleBackupDetector(IServiceScopeFactory scopes, TimeProvider time, ILogger<StaleBackupDetector> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), time);
        var tick = 0;
        try
        {
            while (true)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var store = scope.ServiceProvider.GetRequiredService<IBackupRunPlatformStore>();
                    await store.ExpireStaleAsync(time.GetUtcNow(), stoppingToken);
                    if (tick++ % 4 == 0) await store.ReconcileCapacityAsync(time.GetUtcNow(), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, "Unable to expire stale backup leases."); }
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
