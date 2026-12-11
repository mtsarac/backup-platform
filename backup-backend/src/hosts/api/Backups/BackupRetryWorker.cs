using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Backups;

public sealed class BackupRetryWorker(IServiceScopeFactory scopes, BackupExecutionOptions options, TimeProvider time, ILogger<BackupRetryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.RetryScanInterval, time);
        try
        {
            do
            {
                try { await ScanAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, "Unable to start due backup retries."); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<int> ScanAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IBackupRunPlatformStore>();
        var now = time.GetUtcNow();
        var started = (await store.StartDueRetriesAsync(now, options.RetryScanBatchSize, cancellationToken))
            .Concat(await store.ResumeDueNetworkPausesAsync(now, options.RetryScanBatchSize, cancellationToken)).ToList();
        var push = scope.ServiceProvider.GetRequiredService<IAgentPushDispatcher>();
        foreach (var retry in started)
        {
            try { await push.TrySendPollHintAsync(retry.AgentId, "WorkAvailable", CancellationToken.None); }
            catch (Exception exception) { logger.LogWarning(exception, "Backup retry hint delivery failed; durable polling remains authoritative."); }
        }
        return started.Count;
    }
}
