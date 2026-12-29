using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed partial class DeleteReplicaTaskWorker
{
    private static readonly TimeSpan TransportRetry = TimeSpan.FromSeconds(2);

    private async Task<bool> AuthorizeAsync(DeleteReplicaTaskSnapshot task, BackupTaskLease lease, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await RenewAsync(task, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccess)
            {
                return lease.Renew(response.Value.LeaseExpiresAt);
            }
            if (!BackupTaskLease.IsRetryable(response.Failure))
            {
                return false;
            }
            await DelayRetryAsync(response.Failure, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<AgentBackendResult<DeleteReplicaLeaseResponse>> RenewAsync(DeleteReplicaTaskSnapshot task, CancellationToken cancellationToken) =>
        BackupTaskLease.CallAsync(_identities, task.AgentId, identity => _client.RenewAsync(identity, task.ReplicaId, new DeleteReplicaLeaseRequest
        {
            OperationId = task.OperationId,
            LeaseToken = task.LeaseToken
        }, cancellationToken), cancellationToken);

    private Task CompleteAsync(DeleteReplicaTaskSnapshot task, DeleteReplicaCompletionRequest completion, CancellationToken cancellationToken) =>
        ResultDelivery.SendAsync(
            report => BackupTaskLease.CallAsync(_identities, task.AgentId, identity => _client.CompleteAsync(identity, task.ReplicaId, report, cancellationToken), cancellationToken),
            delay => Task.Delay(delay, _time, cancellationToken),
            _logger, cancellationToken, completion,
            blamesAgent => [Completion(task, blamesAgent ? DeleteReplicaFailureCodes.ResultRefused : DeleteReplicaFailureCodes.ResultNotAccepted)]);

    private Task DelayRetryAsync(AgentBackendFailure failure, CancellationToken cancellationToken) =>
        Task.Delay(failure.RetryAfter is { } delay && delay > TransportRetry ? delay : TransportRetry, _time, cancellationToken);
}
