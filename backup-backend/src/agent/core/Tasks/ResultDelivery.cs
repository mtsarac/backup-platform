using BackupPlatform.Agent.Core.Connectivity;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Tasks;

internal static class ResultDelivery
{
    private static readonly TimeSpan MinimumDelay = TimeSpan.FromSeconds(2);

    public static async Task<int?> SendAsync<T>(Func<T, Task<AgentBackendResult<bool>>> send, Func<TimeSpan, Task> wait,
        ILogger logger, CancellationToken cancellationToken, params T[] reports)
    {
        for (var index = 0; index < reports.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await send(reports[index]).ConfigureAwait(false);
            if (response.IsSuccess) return index;
            if (BackupTaskLease.IsRetryable(response.Failure))
            {
                await wait(response.Failure.RetryAfter is { } requested && requested > MinimumDelay ? requested : MinimumDelay).ConfigureAwait(false);
                continue;
            }
            logger.LogWarning("The platform refused the {Report} report {Attempt} of {Attempts} for good (HTTP {StatusCode}).",
                typeof(T).Name, index + 1, reports.Length, response.Failure.StatusCode);
            if (response.Failure.Kind == AgentBackendFailureKind.Unauthorized) return null;
            index++;
        }
        return null;
    }
}
