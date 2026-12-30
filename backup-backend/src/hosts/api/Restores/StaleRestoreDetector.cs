using BackupPlatform.Application.Restores;

namespace BackupPlatform.Api.Restores;

public sealed record RestoreSweepResult(int LeasesExpired, int UnclaimedWithdrawn);

public sealed class StaleRestoreDetector(IServiceScopeFactory scopes, RestoreExecutionOptions options, TimeProvider time, ILogger<StaleRestoreDetector> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.WaitFirstAsync(options.SweepInterval, time, logger, "Unable to expire stale restores.", token => SweepAsync(token), stoppingToken);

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
