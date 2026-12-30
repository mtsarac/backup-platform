using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Backups;

public sealed class StaleBackupDetector(IServiceScopeFactory scopes, TimeProvider time, ILogger<StaleBackupDetector> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tick = 0;
        return PeriodicLoop.RunAsync(TimeSpan.FromSeconds(15), time, logger, "Unable to expire stale backup leases.", async token =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IBackupRunPlatformStore>();
            await store.ExpireStaleAsync(time.GetUtcNow(), token);
            if (tick++ % 4 == 0) await store.ReconcileCapacityAsync(time.GetUtcNow(), token);
        }, stoppingToken);
    }
}
