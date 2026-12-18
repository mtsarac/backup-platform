using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;

namespace BackupPlatform.UnitTests.Storage.Connections;

public sealed class StorageConnectionTestScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly StorageConnectionTestOptions Options = new()
    {
        Interval = TimeSpan.FromHours(6),
        RetryDelay = TimeSpan.FromMinutes(5)
    };

    [Fact]
    public void AnUntestedConnectionIsDueImmediately()
    {
        Assert.True(StorageConnectionTestSchedule.IsDue(null, null, Now, Options));
    }

    [Theory]
    [InlineData(StorageTestStatus.Succeeded)]
    [InlineData(StorageTestStatus.NotTestable)]
    public void ASuccessfulOrNotTestableConnectionWaitsForThePeriodicInterval(StorageTestStatus status)
    {
        Assert.False(StorageConnectionTestSchedule.IsDue(status, Now.AddHours(-5).AddMinutes(-59), Now, Options));
        Assert.True(StorageConnectionTestSchedule.IsDue(status, Now.AddHours(-6), Now, Options));
    }

    [Fact]
    public void AFailedConnectionRetriesAfterTheRetryDelayInsteadOfTheFullInterval()
    {
        Assert.False(StorageConnectionTestSchedule.IsDue(StorageTestStatus.Failed, Now.AddMinutes(-4).AddSeconds(-59), Now, Options));
        Assert.True(StorageConnectionTestSchedule.IsDue(StorageTestStatus.Failed, Now.AddMinutes(-5), Now, Options));
    }

    [Fact]
    public void ARecoveredConnectionIsScheduledByItsLatestSuccess()
    {
        var failedAt = Now.AddHours(-1);
        var succeededAt = Now.AddMinutes(-10);

        Assert.True(StorageConnectionTestSchedule.IsDue(StorageTestStatus.Failed, failedAt, Now, Options));
        Assert.False(StorageConnectionTestSchedule.IsDue(StorageTestStatus.Succeeded, succeededAt, Now, Options));
    }

    [Fact]
    public void AClockThatMovedBackwardsNeverMakesAConnectionDue()
    {
        Assert.False(StorageConnectionTestSchedule.IsDue(StorageTestStatus.Succeeded, Now.AddMinutes(1), Now, Options));
    }

    [Fact]
    public void TheSweepRunsOftenEnoughToHonourTheShorterDelay()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), Options.SweepInterval);
        Assert.Equal(TimeSpan.FromHours(1), new StorageConnectionTestOptions { Interval = TimeSpan.FromHours(1), RetryDelay = TimeSpan.FromHours(2) }.SweepInterval);
    }

    [Theory]
    [InlineData(0, 5, 1)]
    [InlineData(6, 0, 1)]
    [InlineData(6, 5, 0)]
    public void InvalidOptionsAreRejected(int intervalHours, int retryMinutes, int timeoutMinutes)
    {
        var options = new StorageConnectionTestOptions
        {
            Interval = TimeSpan.FromHours(intervalHours),
            RetryDelay = TimeSpan.FromMinutes(retryMinutes),
            Timeout = TimeSpan.FromMinutes(timeoutMinutes)
        };

        Assert.Throws<InvalidOperationException>(options.ThrowIfInvalid);
    }
}
