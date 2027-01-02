using DotNet.Testcontainers.Containers;

namespace BackupPlatform.IntegrationTests;

internal static class ContainerStartup
{
    internal const int DefaultMaxAttempts = 8;

    internal static async Task<T> StartSqlServerAsync<T>(Func<T> create, Func<T, Task> start, Action<string> writeOutput) where T : IAsyncDisposable
    {
        for (var attempt = 1; ; attempt++)
        {
            var container = create();
            try
            {
                await start(container).ConfigureAwait(false);
                return container;
            }
            catch (Exception startupFailure)
            {
                var retry = attempt == 1 && startupFailure is ContainerNotRunningException;
                if (retry)
                    writeOutput(startupFailure.Message);

                try { await container.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanupFailure) { throw new AggregateException(startupFailure, cleanupFailure); }

                if (!retry)
                    throw;
            }
        }
    }

    internal static T StartWithRetry<T>(Func<T> create, Func<T, Task> start, int maxAttempts = DefaultMaxAttempts, Func<int, TimeSpan>? backoff = null) where T : IAsyncDisposable
    {
        backoff ??= DefaultBackoff;
        for (var attempt = 1; ; attempt++)
        {
            var container = create();
            try
            {
                start(container).GetAwaiter().GetResult();
                return container;
            }
            catch (Exception exception)
            {
                try { container.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
                if (attempt >= maxAttempts)
                    throw new InvalidOperationException($"Failed to start {typeof(T).Name} after {maxAttempts} attempts.", exception);
                Thread.Sleep(backoff(attempt));
            }
        }
    }

    private static TimeSpan DefaultBackoff(int attempt) => TimeSpan.FromMilliseconds(500 * attempt + Random.Shared.Next(0, 500));
}
