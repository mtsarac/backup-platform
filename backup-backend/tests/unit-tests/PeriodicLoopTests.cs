using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests;

public sealed class PeriodicLoopTests
{
    [Fact]
    public async Task Runs_immediately_repeats_at_the_interval_survives_a_failure_and_stops_cleanly()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 14, 8, 0, 0, TimeSpan.Zero));
        using var stopping = new CancellationTokenSource();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        var loop = PeriodicLoop.RunAsync(TimeSpan.FromMinutes(1), time, NullLogger.Instance, "pass failed", _ =>
        {
            if (++runs == 1) first.TrySetResult();
            if (runs == 2)
            {
                second.TrySetResult();
                throw new InvalidOperationException("boom");
            }
            if (runs == 3) third.TrySetResult();
            return Task.CompletedTask;
        }, stopping.Token);

        await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, runs);
        time.Advance(TimeSpan.FromMinutes(1));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time.Advance(TimeSpan.FromMinutes(1));
        await third.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, runs);

        stopping.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Wait_first_runs_after_the_interval_and_stops_before_the_first_pass_when_cancelled()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 14, 8, 0, 0, TimeSpan.Zero));
        using var stopping = new CancellationTokenSource();
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        var loop = PeriodicLoop.WaitFirstAsync(TimeSpan.FromMinutes(1), time, NullLogger.Instance, "pass failed", _ =>
        {
            Interlocked.Increment(ref runs);
            ran.TrySetResult();
            return Task.CompletedTask;
        }, stopping.Token);

        time.Advance(TimeSpan.FromMinutes(1));
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, runs);
        stopping.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(5));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var skipped = 0;
        await PeriodicLoop.WaitFirstAsync(TimeSpan.FromMinutes(1), time, NullLogger.Instance, "pass failed", _ =>
        {
            Interlocked.Increment(ref skipped);
            return Task.CompletedTask;
        }, cancelled.Token);
        Assert.Equal(0, skipped);
    }
}
