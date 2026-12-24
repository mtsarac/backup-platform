using Microsoft.Data.SqlClient;

namespace BackupPlatform.IntegrationTests;

internal static class SqlServerDeadlockRetry
{
    private const int DeadlockVictim = 1205;
    private const int MaxAttempts = 5;

    internal static async Task RunAsync(Func<Task> action, Func<Task>? beforeRetry = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action().ConfigureAwait(false);
                return;
            }
            catch (SqlException exception) when (exception.Number == DeadlockVictim && attempt < MaxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt + Random.Shared.Next(0, 200))).ConfigureAwait(false);
                if (beforeRetry is not null) await beforeRetry().ConfigureAwait(false);
            }
        }
    }
}
