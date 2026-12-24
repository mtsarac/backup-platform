using System.Runtime.ExceptionServices;

namespace BackupPlatform.StorageProviders.Abstractions.Transfer;

public sealed class TransferRateLimiter
{
    public const int MaxChunkBytes = 64 * 1024;
    private const int MinChunkBytes = 512;
    private const long Unlimited = -1;
    private static readonly TimeSpan MinimumWait = TimeSpan.FromMilliseconds(2);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private long _rate;
    private double _tokens;
    private long _stamp;
    private Exception? _fault;
    private TaskCompletionSource _changed = NewSignal();

    public TransferRateLimiter(long? bytesPerSecond = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _stamp = _time.GetTimestamp();
        _rate = Unlimited;
        Apply(bytesPerSecond);
    }

    public bool IsUnlimited => Volatile.Read(ref _rate) == Unlimited && Volatile.Read(ref _fault) is null;

    public long? BytesPerSecond => Volatile.Read(ref _rate) is var rate and >= 0 ? rate : null;

    public void SetRate(long? bytesPerSecond)
    {
        if (bytesPerSecond < 0) throw new ArgumentOutOfRangeException(nameof(bytesPerSecond));
        TaskCompletionSource released;
        lock (_gate)
        {
            Refill();
            Apply(bytesPerSecond);
            released = _changed;
            _changed = NewSignal();
        }
        released.TrySetResult();
    }

    public void Fail(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        TaskCompletionSource released;
        lock (_gate)
        {
            _fault ??= exception;
            released = _changed;
            _changed = NewSignal();
        }
        released.TrySetResult();
    }

    public ValueTask<int> AcquireAsync(int requested, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requested);
        if (IsUnlimited) return ValueTask.FromResult(requested);
        return AcquireLimitedAsync(requested, cancellationToken);
    }

    public void Refund(int bytes)
    {
        if (bytes <= 0) return;
        lock (_gate)
        {
            if (_rate > 0) _tokens = Math.Min(Capacity(_rate), _tokens + bytes);
        }
    }

    private async ValueTask<int> AcquireLimitedAsync(int requested, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan wait;
            Task changed;
            lock (_gate)
            {
                if (_fault is { } fault) ExceptionDispatchInfo.Capture(fault).Throw();
                if (_rate == Unlimited) return requested;
                changed = _changed.Task;
                if (_rate == 0)
                {
                    wait = Timeout.InfiniteTimeSpan;
                }
                else
                {
                    Refill();
                    var chunk = Math.Min(requested, Chunk(_rate));
                    if (_tokens >= chunk)
                    {
                        _tokens -= chunk;
                        return chunk;
                    }
                    wait = TimeSpan.FromSeconds(Math.Max((chunk - _tokens) / _rate, MinimumWait.TotalSeconds));
                }
            }
            if (wait == Timeout.InfiniteTimeSpan)
            {
                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                try { await Task.WhenAny(Task.Delay(wait, _time, stop.Token), changed).ConfigureAwait(false); }
                finally { await stop.CancelAsync().ConfigureAwait(false); }
            }
        }
    }

    private void Apply(long? bytesPerSecond)
    {
        var rate = bytesPerSecond ?? Unlimited;
        var startsLimiting = _rate == Unlimited;
        Volatile.Write(ref _rate, rate);
        _tokens = rate <= 0 ? 0 : startsLimiting ? Capacity(rate) : Math.Min(_tokens, Capacity(rate));
    }

    private void Refill()
    {
        var now = _time.GetTimestamp();
        var elapsedSeconds = (now - _stamp) / (double)_time.TimestampFrequency;
        _stamp = now;
        if (_rate > 0) _tokens = Math.Min(Capacity(_rate), _tokens + elapsedSeconds * _rate);
    }

    public static int Chunk(long rate) => (int)Math.Clamp(rate / 10, MinChunkBytes, MaxChunkBytes);

    public static double Capacity(long rate) => Chunk(rate) + rate / 20.0;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
