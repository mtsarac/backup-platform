using Microsoft.Extensions.Logging;

namespace BackupPlatform;

public static class PeriodicLoop
{
    public static Task RunAsync(TimeSpan interval, TimeProvider time, ILogger logger, string failure, Func<CancellationToken, Task> pass, CancellationToken stoppingToken) =>
        RunAsync(interval, time, logger, failure, pass, stoppingToken, waitFirst: false);

    public static Task WaitFirstAsync(TimeSpan interval, TimeProvider time, ILogger logger, string failure, Func<CancellationToken, Task> pass, CancellationToken stoppingToken) =>
        RunAsync(interval, time, logger, failure, pass, stoppingToken, waitFirst: true);

    private static async Task RunAsync(TimeSpan interval, TimeProvider time, ILogger logger, string failure, Func<CancellationToken, Task> pass, CancellationToken stoppingToken, bool waitFirst)
    {
        using var timer = new PeriodicTimer(interval, time);
        try
        {
            if (waitFirst && !await timer.WaitForNextTickAsync(stoppingToken)) return;
            while (true)
            {
                try { await pass(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, failure); }
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
