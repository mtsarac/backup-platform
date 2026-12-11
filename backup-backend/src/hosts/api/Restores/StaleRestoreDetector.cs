using BackupPlatform.Application.Restores;

namespace BackupPlatform.Api.Restores;

public sealed record RestoreSweepResult(int LeasesExpired, int UnclaimedWithdrawn);

public sealed class StaleRestoreDetector(IServiceScopeFactory scopes, RestoreExecutionOptions options, TimeProvider time, ILogger<StaleRestoreDetector> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SweepInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await SweepAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, "Unable to expire stale restores."); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<RestoreSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IRestorePlatformStore>();
        var now = time.GetUtcNow();
        var expired = await store.ExpireStaleAsync(now, cancellationToken);
        var withdrawn = await store.ExpireUnclaimedAsync(now, options.UnclaimedExpiry, cancellationToken);
        return new RestoreSweepResult(expired, withdrawn);
    }
}
