using BackupPlatform.Api.Monitoring;

namespace BackupPlatform.UnitTests.Monitoring;

public sealed class MonitoringOptionsTests
{
    [Fact]
    public void The_digest_defaults_are_one_hour_and_fifty_runs()
    {
        var options = new MonitoringOptions();

        Assert.Equal(3600, options.FailedRunDigest.IntervalSeconds);
        Assert.Equal(50, options.FailedRunDigest.MaxRuns);
        options.ThrowIfInvalid();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(604801)]
    public void An_invalid_digest_interval_is_rejected(int value)
    {
        var options = new MonitoringOptions();
        options.FailedRunDigest.IntervalSeconds = value;

        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void An_invalid_run_cap_is_rejected(int value)
    {
        var options = new MonitoringOptions();
        options.FailedRunDigest.MaxRuns = value;

        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);
    }
}
