using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Tasks;

public sealed partial class BackupTaskWorker
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(2);

    private Task RenewLoopAsync(BackupTaskSnapshot task, BackupTaskLease lease, CancellationTokenSource requestedCancel,
        CancellationTokenSource requestedPause, CancellationTokenSource timeRulePause, CancellationToken cancellationToken) =>
        lease.KeepRenewingAsync(() => BackupTaskLease.CallAsync(_identities, null, identity => _client.RenewAsync(identity, task.AttemptId,
            new BackupTaskLeaseRequest { LeaseToken = task.LeaseToken }, cancellationToken), cancellationToken),
            async response =>
            {
                if (response.PauseRequested) await requestedPause.CancelAsync().ConfigureAwait(false);
                if (response.TimeRulePauseRequested) await timeRulePause.CancelAsync().ConfigureAwait(false);
                if (response.CancellationRequested) await requestedCancel.CancelAsync().ConfigureAwait(false);
            }, cancellationToken, "backup renewal");

    private async Task ReportLoopAsync(BackupTaskSnapshot task, TaskProgress progress, CancellationToken cancellationToken)
    {
        _time.StartOperation("backup progress");
        _time.EnterOperation("backup progress");
        try
        {
            while (true)
            {
                await _time.ObserveAsync("backup progress", Task.Delay(ProgressInterval, _time, cancellationToken)).ConfigureAwait(false);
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
        finally
        {
            _time.EndOperation("backup progress");
        }
    }

    private async Task CompleteAsync(BackupTaskSnapshot task, BackupTaskCompletionRequest completion, CancellationToken cancellationToken)
    {
        var accepted = await ResultDelivery.SendAsync(
            report => BackupTaskLease.CallAsync(_identities, null, identity => _client.CompleteAsync(identity, task.AttemptId, report, cancellationToken), cancellationToken),
            delay => _time.ObserveAsync("backup worker", Task.Delay(delay, _time, cancellationToken)),
            _logger, cancellationToken,
            completion,
            blamesAgent => [new BackupTaskCompletionRequest
            {
                LeaseToken = completion.LeaseToken, Status = "Failed",
                FailureCode = blamesAgent ? nameof(BackupTaskFailureCode.ResultRefused) : nameof(BackupTaskFailureCode.ResultNotAccepted)
            }]).ConfigureAwait(false);
        if (accepted > 0) await RemoveLocalCopiesAsync(task, completion, cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveLocalCopiesAsync(BackupTaskSnapshot task, BackupTaskCompletionRequest completion, CancellationToken cancellationToken)
    {
        foreach (var written in completion.Destinations.Where(destination => destination.Upload == "Succeeded"))
        {
            if (_localCopies is null || written.Key is null
                || !ManagedBackupLayout.TryParseStorageKey(written.Key, out var layout) || layout?.AttemptId != task.AttemptId) continue;
            var configured = task.Configuration.Destinations.FirstOrDefault(destination =>
                destination.StorageProvider == written.StorageProvider && destination.StorageConnectionId == written.StorageConnectionId);
            if (configured is null || _localCopies.Resolve(configured.StorageProvider, configured.StorageTarget ?? configured.StorageProvider).Provider is not { } storage) continue;
            try
            {
                await storage.DeleteAsync(new StorageObjectKey(written.Key), cancellationToken).ConfigureAwait(false);
            }
            catch (StorageException exception)
            {
                _logger.LogWarning("A copy of a refused backup could not be removed ({Kind}).", exception.Kind);
            }
        }
    }

    private sealed class TaskProgress : IProgress<BackupProgress>
    {
        private BackupProgress? _latest;
        public void Report(BackupProgress value) => Interlocked.Exchange(ref _latest, value);
        public BackupProgress? Take() => Interlocked.Exchange(ref _latest, null);
    }
}

internal sealed class BackupTaskLease : IDisposable
{
    private readonly CancellationTokenSource _expiry;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private DateTimeOffset _expiresAt;

    public BackupTaskLease(DateTimeOffset expiresAt, TimeProvider time)
    {
        _time = time;
        _expiresAt = expiresAt;
        var remaining = expiresAt - time.GetUtcNow();
        _expiry = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, time);
    }

    public static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(10);

    public CancellationToken Token => _expiry.Token;

    public static TimeSpan RenewalDelay(TimeSpan remaining) =>
        TimeSpan.FromTicks(Math.Clamp(remaining.Ticks / 3, TimeSpan.TicksPerMillisecond, RenewalInterval.Ticks));

    public static bool IsRetryable(AgentBackendFailure failure) => failure.Kind is AgentBackendFailureKind.Transient or AgentBackendFailureKind.RateLimited;

    public static async Task<AgentBackendResult<T>> CallAsync<T>(IAgentCredentialStore identities, Guid? agentId,
        Func<AgentLocalIdentity, Task<AgentBackendResult<T>>> call, CancellationToken cancellationToken)
    {
        try
        {
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (identity is null || agentId is { } expected && identity.AgentId != expected)
            {
                return AgentBackendResult<T>.Fail(new AgentBackendFailure(AgentBackendFailureKind.Unauthorized, "The task does not belong to the local identity."));
            }
            return await call(identity).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return AgentBackendResult<T>.Fail(new AgentBackendFailure(AgentBackendFailureKind.Transient, "The task backend could not be reached."));
        }
    }

    public DateTimeOffset ExpiresAt
    {
        get
        {
            lock (_gate)
            {
                return _expiresAt;
            }
        }
    }

    public bool Renew(DateTimeOffset expiresAt)
    {
        lock (_gate)
        {
            var remaining = expiresAt - _time.GetUtcNow();
            if (_expiry.IsCancellationRequested || remaining <= TimeSpan.Zero)
            {
                _expiry.Cancel();
                return false;
            }
            _expiresAt = expiresAt;
            _expiry.CancelAfter(remaining);
            return true;
        }
    }

    public Task KeepRenewingAsync(Func<Task<AgentBackendResult<BackupTaskLeaseResponse>>> renew,
        Func<BackupTaskLeaseResponse, Task> onRenewed, CancellationToken cancellationToken, string? operation = null) =>
        KeepRenewingAsync(async () =>
        {
            var response = await renew().ConfigureAwait(false);
            if (!response.IsSuccess) return IsRetryable(response.Failure);
            if (!Renew(response.Value.LeaseExpiresAt)) return false;
            await onRenewed(response.Value).ConfigureAwait(false);
            return true;
        }, cancellationToken, operation: operation);

    public async Task KeepRenewingAsync(Func<Task<bool>> renew, CancellationToken cancellationToken, bool adaptive = false, string? operation = null)
    {
        if (operation is not null)
        {
            _time.StartOperation(operation);
            _time.EnterOperation(operation);
        }
        try
        {
            while (true)
            {
                var delay = adaptive ? RenewalDelay(ExpiresAt - _time.GetUtcNow()) : RenewalInterval;
                var wait = Task.Delay(delay, _time, cancellationToken);
                await (operation is null ? wait : _time.ObserveAsync(operation, wait)).ConfigureAwait(false);
                if (await renew().ConfigureAwait(false)) continue;
                await LoseAsync().ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            if (operation is not null) _time.EndOperation(operation);
        }
    }

    public Task LoseAsync() => _expiry.CancelAsync();
    public void Dispose() => _expiry.Dispose();
}
