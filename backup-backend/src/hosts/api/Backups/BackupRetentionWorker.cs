using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Backups;

public sealed class BackupRetentionWorker(IServiceScopeFactory scopes, BackupRetentionOptions options, TimeProvider time, ILogger<BackupRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        var loops = new List<Task>
        {
            RunLoopAsync("retention cycle", options.ScanInterval, token => RunRetentionOnceAsync(token), stoppingToken),
            RunLoopAsync("schedule occurrence pruning", options.ScheduleOccurrencePruneInterval, token => RunPruneOnceAsync(token), stoppingToken)
        };
        if (options.StorageSweepEnabled) loops.Add(RunLoopAsync("storage sweep", options.StorageSweepInterval, token => RunStorageSweepOnceAsync(token), stoppingToken));
        await Task.WhenAll(loops);
    }

    private async Task RunLoopAsync(string name, TimeSpan interval, Func<CancellationToken, Task> iteration, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval, time);
        try
        {
            do
            {
                try { await iteration(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, "The backup {Loop} failed; it will run again on its next tick.", name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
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
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, "Audit and share history pruning failed; it will run again on its next tick."); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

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
