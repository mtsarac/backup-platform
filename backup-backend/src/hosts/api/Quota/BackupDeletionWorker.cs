using BackupPlatform.ManagedService.Administration;

namespace BackupPlatform.Api.Quota;

public sealed class BackupDeletionWorker(IServiceScopeFactory scopes, BackupDeletionOptions options, TimeProvider time, ILogger<BackupDeletionWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.Enabled
            ? PeriodicLoop.RunAsync(options.Interval, time, logger, "The backup deletion pass failed; it will run again on its next tick.", token => RunOnceAsync(token), stoppingToken)
            : Task.CompletedTask;

    public async Task<BackupDeletionReport> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<IBackupDeletionService>().RunOnceAsync(time.GetUtcNow(), cancellationToken);
        if (report.Warnings + report.ArtifactsRequested + report.Recorded != 0)
            logger.LogInformation("Backup deletion: {Warnings} warnings, {Requested} backups queued for deletion, {Recorded} records written.", report.Warnings, report.ArtifactsRequested, report.Recorded);
        return report;
    }
}
