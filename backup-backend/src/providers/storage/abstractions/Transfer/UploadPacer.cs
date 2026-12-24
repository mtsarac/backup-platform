namespace BackupPlatform.StorageProviders.Abstractions.Transfer;

public sealed class UploadPolicyException(string message, bool transient = false, Exception? innerException = null) : IOException(message, innerException)
{
    public bool Transient { get; } = transient;
}

public sealed record UploadPacingPolicy(long? BytesPerSecond, bool HoldsSlice, long? MinimumBytesPerSecond, TimeSpan RefreshAfter, TimeSpan ValidFor);

public interface IUploadPolicySource
{
    Task<UploadPacingPolicy> FetchAsync(bool release, CancellationToken cancellationToken);
}

public sealed class UploadPacer : IAsyncDisposable
{
    private const int StartAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    private readonly IUploadPolicySource _source;
    private readonly TimeProvider _time;
    private readonly TransferRateLimiter _limiter;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renewal;
    private UploadPacingPolicy _policy;
    private long _grantedAt;
    private TimeSpan _validFor;
    private bool _sliceTaken;

    private UploadPacer(IUploadPolicySource source, TimeProvider time, UploadPacingPolicy policy, long asked)
    {
        _source = source;
        _time = time;
        _limiter = new TransferRateLimiter(time: time);
        _policy = policy;
        Apply(policy, asked);
        _renewal = RenewAsync(_stop.Token);
    }

    public long? MinimumBytesPerSecond => Volatile.Read(ref _policy).MinimumBytesPerSecond;

    public static async Task<UploadPacer> BeginAsync(IUploadPolicySource source, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var failures = 0;
        var registered = false;
        try
        {
            while (true)
            {
                TimeSpan delay;
                try
                {
                    var asked = time.GetTimestamp();
                    var policy = await source.FetchAsync(release: false, cancellationToken).ConfigureAwait(false);
                    registered |= policy.HoldsSlice;
                    if (policy.BytesPerSecond != 0) return new UploadPacer(source, time, policy, asked);
                    delay = policy.RefreshAfter;
                }
                catch (UploadPolicyException exception) when (exception.Transient && ++failures < StartAttempts)
                {
                    delay = RetryDelay * failures;
                }
                await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch when (registered)
        {
            await ReleaseAsync(source).ConfigureAwait(false);
            throw;
        }
    }

    public Stream Wrap(Stream source) => new ThrottledStream(source, _limiter);

    private void Apply(UploadPacingPolicy policy, long asked)
    {
        Volatile.Write(ref _policy, policy);
        _sliceTaken |= policy.HoldsSlice;
        _grantedAt = asked;
        _validFor = policy.ValidFor;
        _limiter.SetRate(Expired ? 0 : policy.BytesPerSecond);
    }

    private TimeSpan Remaining => _validFor - _time.GetElapsedTime(_grantedAt);

    private bool Expired => _policy.HoldsSlice && Remaining <= TimeSpan.Zero;

    private TimeSpan NotPastTheGrant(TimeSpan delay) => _policy.HoldsSlice && Remaining is var left && left > TimeSpan.Zero && left < delay ? left : delay;

    private void CloseIfExpired()
    {
        if (Expired) _limiter.SetRate(0);
    }

    private async Task RenewAsync(CancellationToken cancellationToken)
    {
        try
        {
            var delay = NotPastTheGrant(_policy.RefreshAfter);
            while (true)
            {
                await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
                CloseIfExpired();
                var asked = _time.GetTimestamp();
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                try
                {
                    var fetch = _source.FetchAsync(release: false, attempt.Token);
                    var patience = Remaining is var left && left > TimeSpan.Zero ? left : _validFor;
                    var policy = _policy.HoldsSlice ? await fetch.WaitAsync(patience, _time, cancellationToken).ConfigureAwait(false) : await fetch.ConfigureAwait(false);
                    Apply(policy, asked);
                    delay = Expired ? RetryDelay : NotPastTheGrant(_policy.RefreshAfter);
                }
                catch (Exception exception) when (exception is TimeoutException || exception is UploadPolicyException { Transient: true })
                {
                    await attempt.CancelAsync().ConfigureAwait(false);
                    CloseIfExpired();
                    delay = NotPastTheGrant(RetryDelay);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _limiter.Fail(exception as UploadPolicyException ?? new UploadPolicyException("The upload limits can no longer be followed.", innerException: exception));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _renewal.ConfigureAwait(false);
        _stop.Dispose();
        if (_sliceTaken) await ReleaseAsync(_source).ConfigureAwait(false);
    }

    private static async Task ReleaseAsync(IUploadPolicySource source)
    {
        using var timeout = new CancellationTokenSource(ReleaseTimeout);
        try { await source.FetchAsync(release: true, timeout.Token).ConfigureAwait(false); }
        catch (Exception exception) when (exception is UploadPolicyException or OperationCanceledException) { }
    }
}
