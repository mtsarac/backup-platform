namespace BackupPlatform.Agent.Core.Connectivity;

public sealed partial class AgentConnectivityService
{
    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        string? cursor = null;
        long? lastPollAt = null;
        long? requestedAt = null;
        long? scheduledAt = null;
        long? notBefore = null;
        var pollFailures = 0;
        var serverPollAfter = TimeSpan.Zero;
        Restriction? retryWindow = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool catchUp, hint;
            Restriction? restriction;
            long attempt;
            lock (_gate)
            {
                catchUp = _catchUpRequested;
                hint = _hintRequested;
                _catchUpRequested = false;
                _hintRequested = false;
                if (_restriction is null)
                {
                    retryWindow = null;
                }
                restriction = retryWindow ?? _restriction;
                attempt = restriction?.Sequence ?? _restrictionSequence;
            }
            var now = Now;
            if (catchUp || hint)
            {
                requestedAt ??= now;
            }
            scheduledAt ??= now;
            var due = requestedAt is { } request ? Math.Min(request, scheduledAt.Value) : scheduledAt.Value;
            if (lastPollAt is { } previous)
            {
                due = Math.Max(due, After(previous, _options.MinimumPollSpacing));
            }
            if (notBefore is { } floor)
            {
                due = Math.Max(due, floor);
            }
            if (restriction is not null)
            {
                retryWindow ??= restriction;
                due = Math.Max(due, restriction.RetryAt);
            }
            if (due <= now)
            {
                if (restriction is not null)
                {
                    await RefreshIdentityIfRejectedAsync(restriction, cancellationToken).ConfigureAwait(false);
                }
                await _time.ObserveAdmissionAsync("poll", cancellationToken).ConfigureAwait(false);
                var outcome = await PollOnceAsync(cursor, pollFailures, serverPollAfter, attempt, cancellationToken).ConfigureAwait(false);
                retryWindow = null;
                lastPollAt = Now;
                requestedAt = null;
                cursor = outcome.Cursor ?? cursor;
                pollFailures = outcome.Failures;
                serverPollAfter = outcome.ServerPollAfter;
                notBefore = outcome.NotBefore is { } wait ? After(lastPollAt.Value, wait) : null;
                scheduledAt = After(lastPollAt.Value, outcome.NextDelay);
                continue;
            }
            await WaitForWakeAsync(Until(due), cancellationToken).ConfigureAwait(false);
        }
    }

    private readonly record struct PollOutcome(string? Cursor, int Failures, TimeSpan ServerPollAfter, TimeSpan NextDelay, TimeSpan? NotBefore);

    private TimeSpan PollPeriod(TimeSpan serverPollAfter) =>
        TimeSpan.FromTicks(Math.Max(_options.PollInterval.Ticks, serverPollAfter.Ticks));

    private async Task<PollOutcome> PollOnceAsync(string? cursor, int failures, TimeSpan serverPollAfter, long attempt, CancellationToken cancellationToken)
    {
        var identity = Identity;
        var result = await GuardAsync("poll", () => _client.PollAsync(identity, cursor, cancellationToken)).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            var response = result.Value;
            var next = response.NextPollAfterSeconds > 0 ? TimeSpan.FromSeconds(response.NextPollAfterSeconds) : TimeSpan.Zero;
            ClearRestriction(attempt);
            LogPollSucceeded(identity.AgentId, response.Tasks.Count, response.NextPollAfterSeconds);
            if (_taskSink is not null)
            {
                foreach (var task in response.Tasks)
                {
                    _taskSink.TryPublish(task);
                }
            }
            return new PollOutcome(string.IsNullOrEmpty(response.Cursor) ? null : response.Cursor, 0, next,
                _backoff.AddJitter(PollPeriod(next)), null);
        }

        var failure = result.Failure;
        failures++;
        var period = PollPeriod(serverPollAfter);
        TimeSpan nextDelay;
        TimeSpan notBefore;
        switch (failure.Kind)
        {
            case AgentBackendFailureKind.Unauthorized:
                SetRestriction(AgentChannelState.Unauthorized, null, "poll rejected the credential");
                nextDelay = _backoff.AddJitter(period);
                notBefore = TimeSpan.Zero;
                break;
            case AgentBackendFailureKind.ProtocolIncompatible:
                SetRestriction(AgentChannelState.ProtocolIncompatible, failure.Error?.Action, "poll reported a protocol mismatch");
                nextDelay = _backoff.AddJitter(period);
                notBefore = TimeSpan.Zero;
                break;
            case AgentBackendFailureKind.RateLimited:
                notBefore = ClampRetryAfter(failure.RetryAfter) ?? _backoff.GetDelay(failures - 1);
                nextDelay = TimeSpan.FromTicks(Math.Max(_backoff.AddJitter(period).Ticks, notBefore.Ticks));
                break;
            default:
                notBefore = _backoff.GetDelay(failures - 1);
                nextDelay = TimeSpan.FromTicks(Math.Max(_backoff.AddJitter(period).Ticks, notBefore.Ticks));
                break;
        }
        LogPollFailed(identity.AgentId, failure.Kind, failure.Description, failures, nextDelay, _backendHost);
        return new PollOutcome(null, failures, serverPollAfter, nextDelay, notBefore);
    }
}
