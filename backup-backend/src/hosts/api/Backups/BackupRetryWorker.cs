using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Backups;

public sealed class BackupRetryWorker(IServiceScopeFactory scopes, BackupExecutionOptions options, TimeProvider time, ILogger<BackupRetryWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(options.RetryScanInterval, time, logger, "Unable to start due backup retries; it will run again on its next tick.", token => ScanAsync(token), stoppingToken);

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
