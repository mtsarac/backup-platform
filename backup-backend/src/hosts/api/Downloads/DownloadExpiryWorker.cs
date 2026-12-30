using BackupPlatform.Application.Downloads;

namespace BackupPlatform.Api.Downloads;

public sealed class DownloadExpiryWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<DownloadExpiryWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(TimeSpan.FromSeconds(15), time, logger, "Download expiry or expiry audit persistence failed; it will run again on its next tick.", async token =>
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDownloadPlatformStore>().ExpireAsync(time.GetUtcNow(), token);
        }, stoppingToken);
}
