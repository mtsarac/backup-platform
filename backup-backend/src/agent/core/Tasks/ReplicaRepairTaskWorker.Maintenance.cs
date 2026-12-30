using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Backups;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed partial class ReplicaRepairTaskWorker
{
    private static readonly TimeSpan TransportRetry = TimeSpan.FromSeconds(2);

    private async Task<bool> AuthorizeAsync(RepairRun run, CancellationToken cancellationToken)
    {
        var task = run.Snapshot;
        var response = await SendAsync(task, identity => _client.RenewAsync(identity, task.OperationId,
            new ReplicaRepairLeaseRequest { LeaseToken = task.LeaseToken }, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            return false;
        }
        if (response.Value.CancellationRequested)
        {
            run.RequestCancellation();
        }
        return run.Lease.Renew(response.Value.LeaseExpiresAt);
    }

    private Task CompleteAsync(ReplicaRepairTaskSnapshot task, ReplicaRepairCompletionRequest completion, string? writtenKey, CancellationToken cancellationToken)
    {
        var orphan = completion.OrphanKey ?? writtenKey;
        return ResultDelivery.SendAsync(
            report => BackupTaskLease.CallAsync(_identities, task.AgentId, identity => _client.CompleteAsync(identity, task.OperationId, report, cancellationToken), cancellationToken),
            delay => Task.Delay(delay, _time, cancellationToken),
            _logger, cancellationToken, completion, blamesAgent =>
            {
                var refused = Failed(task, blamesAgent ? RepairFailure.ResultRefused : RepairFailure.ResultNotAccepted, "The platform refused the repair result.");
                return orphan is null ? [refused] : [refused with { OrphanKey = orphan, OrphanQuarantine = completion.OrphanQuarantine }, refused];
            });
    }

    private async Task<AgentBackendResult<T>> SendAsync<T>(ReplicaRepairTaskSnapshot task,
        Func<AgentLocalIdentity, Task<AgentBackendResult<T>>> call, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await BackupTaskLease.CallAsync(_identities, task.AgentId, call, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess || !BackupTaskLease.IsRetryable(result.Failure))
            {
                return result;
            }
            await Task.Delay(result.Failure.RetryAfter is { } delay && delay > TransportRetry ? delay : TransportRetry, _time, cancellationToken).ConfigureAwait(false);
        }
    }

}
