using System.Threading.Channels;
using BackupPlatform.StorageProviders.Abstractions.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests.Transfer;

public sealed class UploadPacerTests
{
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Valid = TimeSpan.FromSeconds(10);

    private static UploadPacingPolicy Slice(long rate) => new(rate, HoldsSlice: true, rate, Refresh, Valid);

    private static async Task SettleAsync(FakeTimeProvider time, TimeSpan advance)
    {
        time.Advance(advance);
        for (var i = 0; i < 20; i++) await Task.Yield();
        await Task.Delay(1);
    }

    private static async Task AdvanceUntilAsync(Task completed, FakeTimeProvider time, SignalingClock clock)
    {
        while (!completed.IsCompleted) time.Advance(await clock.NextTimerAsync());
    }

    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task A_renewal_that_never_answers_holds_the_transfer_when_the_slice_runs_out()
    {
        var time = new FakeTimeProvider();
        var clock = new SignalingClock(time);
        var source = new Source(call => call == 1 ? Task.FromResult(Slice(500_000)) : new TaskCompletionSource<UploadPacingPolicy>().Task);
        await using var pacer = await UploadPacer.BeginAsync(source, clock, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[1 << 20]));
        Assert.Equal(TransferRateLimiter.Chunk(500_000), await stream.ReadAsync(new byte[1 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));

        await SettleAsync(time, Refresh);
        Assert.Equal(TransferRateLimiter.Chunk(500_000), await stream.ReadAsync(new byte[1 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        time.Advance(Valid);
        await AdvanceUntilAsync(source.ThirdCall, time, clock);
        var held = stream.ReadAsync(new byte[1 << 20]).AsTask();
        await SettleAsync(time, TimeSpan.FromSeconds(30));

        Assert.False(held.IsCompleted, "the slice may belong to another upload by now");
    }

    [Fact]
    public async Task Pacer_adapts_rate_immediately_when_window_transition_renews_policy()
    {
        var time = new FakeTimeProvider();
        var clock = new SignalingClock(time);
        var secondCall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source(call =>
        {
            if (call == 1) return Task.FromResult(new UploadPacingPolicy(200_000, HoldsSlice: false, 200_000, TimeSpan.FromSeconds(2), Valid));
            secondCall.TrySetResult();
            return Task.FromResult(new UploadPacingPolicy(1_000_000, HoldsSlice: false, 1_000_000, TimeSpan.FromSeconds(10), Valid));
        });

        await using var pacer = await UploadPacer.BeginAsync(source, clock, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[2 << 20]));

        Assert.Equal(TransferRateLimiter.Chunk(200_000), await stream.ReadAsync(new byte[2 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));

        await AdvanceUntilAsync(secondCall.Task, time, clock);
        await SettleAsync(time, TimeSpan.FromMilliseconds(100));

        Assert.Equal(TransferRateLimiter.Chunk(1_000_000), await stream.ReadAsync(new byte[2 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task A_wall_clock_step_does_not_change_how_long_a_slice_is_held(int stepHours)
    {
        var time = new FakeTimeProvider();
        var skewed = new SkewedClock(time);
        var clock = new SignalingClock(skewed);
        var source = new Source(call => call == 1 ? Task.FromResult(Slice(500_000)) : Task.FromException<UploadPacingPolicy>(new UploadPolicyException("backend away", transient: true)));
        await using var pacer = await UploadPacer.BeginAsync(source, clock, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[1 << 20]));
        skewed.Skew = TimeSpan.FromHours(stepHours);

        await AdvanceUntilAsync(source.ThirdCall, time, clock);
        await SettleAsync(time, TimeSpan.FromMilliseconds(100));
        Assert.True(await stream.ReadAsync(new byte[1024]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)) > 0, "the slice is still valid");

        for (var second = 0; second < 10; second++) await SettleAsync(time, TimeSpan.FromSeconds(1));
        var held = stream.ReadAsync(new byte[1 << 20]).AsTask();
        await SettleAsync(time, TimeSpan.FromSeconds(30));
        Assert.False(held.IsCompleted, "the slice has run out");
    }

    [Fact]
    public async Task An_outage_longer_than_the_slice_ends_when_a_later_answer_arrives()
    {
        var time = new FakeTimeProvider();
        var back = false;
        var asked = Pending<bool>();
        var answer = Pending<UploadPacingPolicy>();
        var source = new Source(call =>
        {
            if (call == 1) return Task.FromResult(Slice(500_000));
            if (!back) return Task.FromException<UploadPacingPolicy>(new UploadPolicyException("backend away", transient: true));
            asked.TrySetResult(true);
            return answer.Task;
        });
        var clock = new SignalingClock(time);
        await using var pacer = await UploadPacer.BeginAsync(source, clock, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[1 << 20]));
        for (var second = 0; second < 25; second++) await SettleAsync(time, TimeSpan.FromSeconds(1));
        var held = stream.ReadAsync(new byte[1 << 20]).AsTask();
        await SettleAsync(time, TimeSpan.FromSeconds(1));
        Assert.False(held.IsCompleted, "the slice ran out during the outage");

        back = true;
        await SettleAsync(time, TimeSpan.FromSeconds(1));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await SettleAsync(time, TimeSpan.FromSeconds(1));
        answer.SetResult(Slice(250_000));
        await SettleAsync(time, TimeSpan.Zero);
        await SettleAsync(time, TimeSpan.FromSeconds(1));

        Assert.Equal(TransferRateLimiter.Chunk(250_000), await held.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_slow_first_answer_is_renewed_before_its_grant_ends()
    {
        var time = new FakeTimeProvider();
        var first = Pending<UploadPacingPolicy>();
        var second = Pending<bool>();
        var source = new Source(call =>
        {
            if (call == 1) return first.Task;
            second.TrySetResult(true);
            return Task.FromResult(Slice(500_000));
        });
        var clock = new SignalingClock(time);
        var begin = UploadPacer.BeginAsync(source, clock, default);
        time.Advance(TimeSpan.FromSeconds(8));
        first.SetResult(Slice(500_000));
        await using var pacer = await begin.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(2), await clock.NextTimerAsync());

        await SettleAsync(time, TimeSpan.FromSeconds(2));

        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_grant_that_is_over_when_it_arrives_does_not_open_the_upload()
    {
        var time = new FakeTimeProvider();
        var first = Pending<UploadPacingPolicy>();
        var source = new Source(call => call == 1 ? first.Task : new TaskCompletionSource<UploadPacingPolicy>().Task);
        var begin = UploadPacer.BeginAsync(source, time, default);
        time.Advance(TimeSpan.FromSeconds(11));
        first.SetResult(Slice(500_000));
        await using var pacer = await begin.WaitAsync(TimeSpan.FromSeconds(10));
        await using var stream = pacer.Wrap(new MemoryStream(new byte[1 << 20]));

        var held = stream.ReadAsync(new byte[1 << 20]).AsTask();
        await SettleAsync(time, TimeSpan.FromSeconds(1));

        Assert.False(held.IsCompleted, "the grant was over before it arrived");
    }

    private sealed class SignalingClock(TimeProvider inner) : TimeProvider
    {
        private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            if (dueTime != Timeout.InfiniteTimeSpan) _timers.Writer.TryWrite(dueTime);
            return timer;
        }

        public Task<TimeSpan> NextTimerAsync() => _timers.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class Source(Func<int, Task<UploadPacingPolicy>> answer) : IUploadPolicySource
    {
        private readonly TaskCompletionSource _third = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public Task ThirdCall => _third.Task;

        public Task<UploadPacingPolicy> FetchAsync(bool release, CancellationToken cancellationToken)
        {
            if (release) return Task.FromResult(new UploadPacingPolicy(null, false, null, Refresh, Valid));
            var call = Interlocked.Increment(ref _calls);
            if (call == 3) _third.TrySetResult();
            return answer(call);
        }
    }
}
