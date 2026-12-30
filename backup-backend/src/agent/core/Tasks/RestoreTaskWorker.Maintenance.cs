using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed partial class RestoreTaskWorker
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(2);

    private Task RenewLoopAsync(RestoreTaskSnapshot task, BackupTaskLease lease, CancellationTokenSource requestedCancel, CancellationToken cancellationToken) =>
        lease.KeepRenewingAsync(() => BackupTaskLease.CallAsync(_identities, null, identity => _client.RenewAsync(identity, task.AttemptId,
            new BackupTaskLeaseRequest { LeaseToken = task.LeaseToken }, cancellationToken), cancellationToken),
            response => response.CancellationRequested ? requestedCancel.CancelAsync() : Task.CompletedTask, cancellationToken);

    private async Task ReportLoopAsync(RestoreTaskSnapshot task, TaskProgress progress, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(ProgressInterval, _time, cancellationToken).ConfigureAwait(false);
                if (progress.Take() is not { } current)
                {
                    continue;
                }
                await BackupTaskLease.CallAsync(_identities, null, identity => _client.ReportProgressAsync(identity, task.AttemptId, new BackupTaskProgressRequest
                {
                    LeaseToken = task.LeaseToken,
                    Stage = current.Stage.ToString(),
                    Percent = current.Percent
                }, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task CompleteAsync(RestoreTaskSnapshot task, RestoreTaskCompletionRequest completion, CancellationToken cancellationToken)
    {
        var state = task.Purpose == "Execution" && completion.TargetState != nameof(DatabaseRestoreTargetState.NotModified)
            ? DatabaseRestoreTargetState.Unknown : DatabaseRestoreTargetState.NotModified;
        await ResultDelivery.SendAsync(
            report => BackupTaskLease.CallAsync(_identities, null, identity => _client.CompleteAsync(identity, task.AttemptId, report, cancellationToken), cancellationToken),
            delay => Task.Delay(delay, _time, cancellationToken),
            _logger, cancellationToken, completion,
            blamesAgent => [RestoreTaskResultMapper.Failure(completion.LeaseToken,
                blamesAgent ? RestoreAgentFailureCodes.ResultRefused : RestoreAgentFailureCodes.ResultNotAccepted, state)]).ConfigureAwait(false);
    }

    private sealed class TaskProgress : IProgress<RestoreProgress>
    {
        private RestoreProgress? _latest;
        public void Report(RestoreProgress value) => Interlocked.Exchange(ref _latest, value);
        public RestoreProgress? Take() => Interlocked.Exchange(ref _latest, null);
    }
}
