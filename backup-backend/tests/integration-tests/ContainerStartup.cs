using DotNet.Testcontainers.Containers;

namespace BackupPlatform.IntegrationTests;

internal static class ContainerStartup
{
    internal const int DefaultMaxAttempts = 8;

    internal static Task<T> StartSqlServerAsync<T>(
        Func<T> create,
        Func<T, Task> start,
        Action<string> writeOutput,
        int maxAttempts = DefaultMaxAttempts,
        Func<int, TimeSpan>? backoff = null) where T : IAsyncDisposable
    {
        var exited = false;
        return StartAsync(
            create,
            start,
            (failure, attempt) =>
            {
                if (failure is ContainerNotRunningException)
                {
                    if (exited)
                        return false;
                    exited = true;
                    writeOutput(failure.Message);
                    return true;
                }

                return attempt < maxAttempts && IsPortCollision(failure);
            },
            maxAttempts,
            backoff,
            wrapMaxAttemptsFailure: false);
    }

    internal static T StartWithRetry<T>(Func<T> create, Func<T, Task> start, int maxAttempts = DefaultMaxAttempts, Func<int, TimeSpan>? backoff = null) where T : IAsyncDisposable =>
        StartAsync(
            create,
            start,
            (_, attempt) => attempt < maxAttempts,
            maxAttempts,
            backoff,
            wrapMaxAttemptsFailure: true).GetAwaiter().GetResult();

    private static async Task<T> StartAsync<T>(
        Func<T> create,
        Func<T, Task> start,
        Func<Exception, int, bool> shouldRetry,
        int maxAttempts,
        Func<int, TimeSpan>? backoff,
        bool wrapMaxAttemptsFailure) where T : IAsyncDisposable
    {
        backoff ??= DefaultBackoff;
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
                var retry = shouldRetry(startupFailure, attempt);

                try { await container.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanupFailure)
                {
                    if (!wrapMaxAttemptsFailure)
                        throw new AggregateException(startupFailure, cleanupFailure);
                }

                if (!retry)
                {
                    if (wrapMaxAttemptsFailure && attempt >= maxAttempts)
                        throw new InvalidOperationException($"Failed to start {typeof(T).Name} after {maxAttempts} attempts.", startupFailure);
                    throw;
                }

                var delay = backoff(attempt);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay).ConfigureAwait(false);
            }
        }
    }

    private static bool IsPortCollision(Exception failure) =>
        failure.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
        || failure.Message.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase);

    private static TimeSpan DefaultBackoff(int attempt) => TimeSpan.FromMilliseconds(500 * attempt + Random.Shared.Next(0, 500));
}
