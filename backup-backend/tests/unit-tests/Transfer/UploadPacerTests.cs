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

    private static async Task AdvanceUntilAsync(Task completed, FakeTimeProvider time, TimeSpan step)
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!completed.IsCompleted)
        {
            guard.Token.ThrowIfCancellationRequested();
            time.Advance(step);
            await Task.Yield();
        }
    }

    [Fact]
    public async Task A_renewal_that_never_answers_holds_the_transfer_when_the_slice_runs_out()
    {
        var time = new FakeTimeProvider();
        var source = new Source(call => call == 1 ? Task.FromResult(Slice(500_000)) : new TaskCompletionSource<UploadPacingPolicy>().Task);
        await using var pacer = await UploadPacer.BeginAsync(source, time, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[1 << 20]));
        Assert.Equal(TransferRateLimiter.Chunk(500_000), await stream.ReadAsync(new byte[1 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));

        await SettleAsync(time, Refresh);
        Assert.Equal(TransferRateLimiter.Chunk(500_000), await stream.ReadAsync(new byte[1 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        time.Advance(Valid);
        await AdvanceUntilAsync(source.ThirdCall, time, TimeSpan.FromSeconds(1));
        var held = stream.ReadAsync(new byte[1 << 20]).AsTask();
        await SettleAsync(time, TimeSpan.FromSeconds(30));

        Assert.False(held.IsCompleted, "the slice may belong to another upload by now");
    }

    [Fact]
    public async Task Pacer_adapts_rate_immediately_when_window_transition_renews_policy()
    {
        var time = new FakeTimeProvider();
        var secondCall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source(call =>
        {
            if (call == 1) return Task.FromResult(new UploadPacingPolicy(200_000, HoldsSlice: false, 200_000, TimeSpan.FromSeconds(2), Valid));
            secondCall.TrySetResult();
            return Task.FromResult(new UploadPacingPolicy(1_000_000, HoldsSlice: false, 1_000_000, TimeSpan.FromSeconds(10), Valid));
        });

        await using var pacer = await UploadPacer.BeginAsync(source, time, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[2 << 20]));

        Assert.Equal(TransferRateLimiter.Chunk(200_000), await stream.ReadAsync(new byte[2 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));

        await AdvanceUntilAsync(secondCall.Task, time, TimeSpan.FromSeconds(1));
        await SettleAsync(time, TimeSpan.FromMilliseconds(100));

        Assert.Equal(TransferRateLimiter.Chunk(1_000_000), await stream.ReadAsync(new byte[2 << 20]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task A_wall_clock_step_does_not_change_how_long_a_slice_is_held(int stepHours)
    {
        var time = new FakeTimeProvider();
        var clock = new SkewedClock(time);
        var source = new Source(call => call == 1 ? Task.FromResult(Slice(500_000)) : Task.FromException<UploadPacingPolicy>(new UploadPolicyException("backend away", transient: true)));
        await using var pacer = await UploadPacer.BeginAsync(source, clock, default);
        await using var stream = pacer.Wrap(new MemoryStream(new byte[1 << 20]));
        clock.Skew = TimeSpan.FromHours(stepHours);

        await AdvanceUntilAsync(source.ThirdCall, time, TimeSpan.FromSeconds(1));
        await SettleAsync(time, TimeSpan.FromMilliseconds(100));
        Assert.True(await stream.ReadAsync(new byte[1024]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)) > 0, "the slice is still valid");

        for (var second = 0; second < 10; second++) await SettleAsync(time, TimeSpan.FromSeconds(1));
        var held = stream.ReadAsync(new byte[1 << 20]).AsTask();
        await SettleAsync(time, TimeSpan.FromSeconds(30));
        Assert.False(held.IsCompleted, "the slice has run out");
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
