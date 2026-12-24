using BackupPlatform.UnitTests.RestorePipeline;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests.Backup;

public sealed class SteppedClockPipelineTests
{
    private static readonly TimeSpan Work = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StepBack = TimeSpan.FromHours(-1);

    [Fact]
    public async Task A_wall_clock_step_during_a_backup_does_not_change_its_durations()
    {
        var time = new FakeTimeProvider();
        var clock = new SkewedClock(time);
        using var harness = new PipelineHarness(time: clock);
        harness.Storage.OnVerify = (_, _) =>
        {
            time.Advance(Work);
            clock.Skew = StepBack;
            return null;
        };

        var result = await harness.RunAsync();

        var destination = Assert.Single(result.Destinations);
        Assert.Equal(Work, destination.FinishedAt - destination.StartedAt);
        Assert.Equal(Work, result.FinishedAt - result.StartedAt);
        Assert.All(result.Stages, stage => Assert.True(stage.FinishedAt >= stage.StartedAt, $"{stage.Stage} finished before it started"));
    }

    [Fact]
    public async Task The_provider_stamps_its_times_from_the_clock_of_the_backup()
    {
        var time = new FakeTimeProvider();
        var clock = new SkewedClock(time);
        using var harness = new PipelineHarness(time: clock);
        TimeSpan? providerElapsed = null;
        harness.Provider.Execute = (request, progress, _) =>
        {
            var started = request.Clock!.GetUtcNow();
            time.Advance(Work);
            clock.Skew = StepBack;
            providerElapsed = request.Clock.GetUtcNow() - started;
            return Task.FromResult(harness.Provider.WriteBackup(request, progress));
        };

        await harness.RunAsync();

        Assert.Equal(Work, providerElapsed);
    }

    [Fact]
    public async Task A_wall_clock_step_during_a_restore_does_not_change_its_durations()
    {
        var time = new FakeTimeProvider();
        var clock = new SkewedClock(time);
        using var harness = new RestorePipelineHarness(time: clock);
        harness.Provider.PreCheckAsync = (_, _) =>
        {
            time.Advance(Work);
            clock.Skew = StepBack;
            return Task.FromResult(harness.Provider.PreCheck);
        };

        var result = await harness.RunAsync();

        Assert.Equal(Work, result.FinishedAt - result.StartedAt);
        Assert.All(result.Stages, stage => Assert.True(stage.FinishedAt >= stage.StartedAt, $"{stage.Stage} finished before it started"));
    }
}
