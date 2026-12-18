using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Storage;

public sealed class StorageConnectionTestOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(6);
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan SweepInterval => RetryDelay < Interval ? RetryDelay : Interval;

    public void ThrowIfInvalid()
    {
        if (Interval <= TimeSpan.Zero) throw new InvalidOperationException("Storage:ConnectionTest:Interval must be positive.");
        if (RetryDelay <= TimeSpan.Zero) throw new InvalidOperationException("Storage:ConnectionTest:RetryDelay must be positive.");
        if (Timeout <= TimeSpan.Zero) throw new InvalidOperationException("Storage:ConnectionTest:Timeout must be positive.");
    }
}

public static class StorageConnectionTestSchedule
{
    public static bool IsDue(StorageTestStatus? lastStatus, DateTimeOffset? lastTestedAt, DateTimeOffset now, StorageConnectionTestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (lastTestedAt is not { } testedAt) return true;
        var delay = lastStatus == StorageTestStatus.Failed ? options.RetryDelay : options.Interval;
        var elapsed = now - testedAt;
        return elapsed >= delay;
    }
}
