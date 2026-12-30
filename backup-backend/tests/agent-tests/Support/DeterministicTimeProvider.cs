using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.AgentTests.Support;

internal sealed class DeterministicTimeProvider : FakeTimeProvider
{
    private readonly object _gate = new();
    private readonly HashSet<TrackedTimer> _timers = [];

    public TimeSpan QuietPeriod { get; set; } = TimeSpan.FromMilliseconds(15);

    public DeterministicTimeProvider() : base(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)) { }

    public async Task DrainAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await Task.Yield();
            bool due;
            lock (_gate) due = _timers.Any(timer => timer.DueAt is { } at && at <= GetUtcNow());
            if (due)
            {
                base.Advance(TimeSpan.Zero);
                continue;
            }
            await Task.Delay(QuietPeriod);
            lock (_gate) due = _timers.Any(timer => timer.DueAt is { } at && at <= GetUtcNow());
            if (!due) return;
        }
        throw new TimeoutException("Deterministic timers did not settle.");
    }

    public async Task AdvanceAsync(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        await DrainAsync();
        var target = GetUtcNow() + duration;
        while (GetUtcNow() < target)
        {
            DateTimeOffset next;
            lock (_gate)
                next = _timers.Where(timer => timer.DueAt.HasValue).Select(timer => timer.DueAt!.Value).DefaultIfEmpty(target).Min();
            if (next > target) next = target;
            base.Advance(next - GetUtcNow());
            await DrainAsync();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TrackedTimer(this, callback, state);
        timer.Inner = base.CreateTimer(timer.Fire, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(dueTime, period);
        return timer;
    }

    private sealed class TrackedTimer(DeterministicTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period;
        private bool _disposed;
        public ITimer Inner { get; set; } = null!;
        public DateTimeOffset? DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                if (_disposed) return false;
                _period = period;
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner.GetUtcNow() + dueTime;
                owner._timers.Add(this);
                var changed = Inner.Change(dueTime, period);
                return changed;
            }
        }

        public void Fire(object? unused)
        {
            lock (owner._gate)
            {
                DueAt = _period > TimeSpan.Zero ? owner.GetUtcNow() + _period : null;
            }
            callback(state);
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                _disposed = true;
                DueAt = null;
                owner._timers.Remove(this);
                Inner.Dispose();
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
