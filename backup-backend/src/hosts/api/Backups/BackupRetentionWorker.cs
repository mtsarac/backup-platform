using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Backups;

public sealed class BackupRetentionWorker(IServiceScopeFactory scopes, BackupRetentionOptions options, TimeProvider time, ILogger<BackupRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        var loops = new List<Task>
        {
            PeriodicLoop.RunAsync(options.ScanInterval, time, logger, "The backup retention cycle failed; it will run again on its next tick.", token => RunRetentionOnceAsync(token), stoppingToken),
            PeriodicLoop.RunAsync(options.ScheduleOccurrencePruneInterval, time, logger, "The backup schedule occurrence pruning failed; it will run again on its next tick.", token => RunPruneOnceAsync(token), stoppingToken)
        };
        if (options.StorageSweepEnabled)
            loops.Add(PeriodicLoop.RunAsync(options.StorageSweepInterval, time, logger, "The backup storage sweep failed; it will run again on its next tick.", token => RunStorageSweepOnceAsync(token), stoppingToken));
        await Task.WhenAll(loops);
    }

    public async Task<RetentionCycleResult> RunRetentionOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<BackupRetentionService>().RunCycleAsync(cancellationToken);
        if (result != new RetentionCycleResult(0, 0, 0, 0, 0, 0))
        {
            logger.LogInformation("Backup retention cycle: examined {Examined} artifacts, marked {Marked} replicas for deletion, claimed {Claimed}, deleted {Deleted}, failed {Failed}, lost lease {LeaseLost}.",
                result.ArtifactsExamined, result.ReplicasMarkedForDeletion, result.DeletionsClaimed, result.Deleted, result.Failed, result.LeaseLost);
        }
        return result;
    }

    public async Task<StorageSweepReport> RunStorageSweepOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<BackupStorageSweeper>().SweepAsync(cancellationToken);
        if (report.OrphansDeleted + report.PartialUploadsDeleted + report.Failed + report.StoragesUnavailable != 0)
        {
            logger.LogInformation("Backup storage sweep: examined {Examined} entries, deleted {Orphans} orphans and {Partials} abandoned uploads, {Failed} failures, {Unavailable} storages unavailable, truncated {Truncated}.",
                report.Examined, report.OrphansDeleted, report.PartialUploadsDeleted, report.Failed, report.StoragesUnavailable, report.Truncated);
        }
        return report;
    }

    public async Task<int> RunPruneOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var pruned = await scope.ServiceProvider.GetRequiredService<BackupRetentionService>().PruneScheduleOccurrencesAsync(cancellationToken);
        if (pruned != 0) logger.LogInformation("Pruned {Count} decided schedule occurrences.", pruned);
        return pruned;
    }
}

public sealed class AuditAndShareHistoryPruningWorker(
    IServiceScopeFactory scopes,
    BackupRetentionOptions options,
    TimeProvider time,
    ILogger<AuditAndShareHistoryPruningWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.Enabled
            ? PeriodicLoop.RunAsync(TimeSpan.FromHours(1), time, logger, "Audit and share history pruning failed; it will run again on its next tick.", token => RunOnceAsync(token), stoppingToken)
            : Task.CompletedTask;

    public async Task<AuditHistoryPruneResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IBackupSharePlatformStore>().PruneHistoryAsync(time.GetUtcNow(), cancellationToken);
        if (result.AuditEventsRemoved + result.DownloadSessionsRemoved + result.SharesRemoved > 0)
        {
            logger.LogInformation(
                "Pruned {AuditEvents} audit events, {DownloadSessions} download sessions, and {Shares} backup shares past retention.",
                result.AuditEventsRemoved,
                result.DownloadSessionsRemoved,
                result.SharesRemoved);
        }
        return result;
    }
}
