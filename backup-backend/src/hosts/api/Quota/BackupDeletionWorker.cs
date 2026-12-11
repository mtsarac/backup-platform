using BackupPlatform.ManagedService.Administration;

namespace BackupPlatform.Api.Quota;

public sealed class BackupDeletionWorker(IServiceScopeFactory scopes, BackupDeletionOptions options, TimeProvider time, ILogger<BackupDeletionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(options.Interval, time);
        try
        {
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "The backup deletion pass failed; it will run again on its next tick.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task<BackupDeletionReport> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<IBackupDeletionService>().RunOnceAsync(time.GetUtcNow(), cancellationToken);
        if (report.Warnings + report.ArtifactsRequested + report.Recorded != 0)
            logger.LogInformation("Backup deletion: {Warnings} warnings, {Requested} backups queued for deletion, {Recorded} records written.", report.Warnings, report.ArtifactsRequested, report.Recorded);
        return report;
    }
}
