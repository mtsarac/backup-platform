namespace BackupPlatform.Domain.Backups;

public enum BackupBackoffStrategy
{
    Fixed = 1,
    Exponential = 2
}

public sealed record BackupRetryPolicy
{
    public const int MaximumAttemptsLimit = 10;
    public static readonly TimeSpan MinimumDelayLimit = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaximumDelayLimit = TimeSpan.FromHours(24);

    public static BackupRetryPolicy Default { get; } = new();

    public int MaxAttempts { get; init; } = 3;
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMinutes(10);
    public BackupBackoffStrategy Backoff { get; init; } = BackupBackoffStrategy.Exponential;

    public double Jitter { get; init; } = 0.2;

    public BackupRetryPolicy Validate()
    {
        if (MaxAttempts is < 1 or > MaximumAttemptsLimit) throw new ArgumentException("MaxAttempts is out of range.");
        if (InitialDelay < MinimumDelayLimit || InitialDelay > MaximumDelayLimit) throw new ArgumentException("InitialDelay is out of range.");
        if (MaxDelay < InitialDelay || MaxDelay > MaximumDelayLimit) throw new ArgumentException("MaxDelay must be between InitialDelay and the upper limit.");
        if (!Enum.IsDefined(Backoff)) throw new ArgumentException("Unknown backoff strategy.");
        if (!double.IsFinite(Jitter) || Jitter is < 0 or > 1) throw new ArgumentException("Jitter must be between 0 and 1.");
        return this;
    }

    public bool HasAttemptsRemaining(int attemptsUsed) => attemptsUsed < MaxAttempts;

    public TimeSpan DelayAfter(int failedAttemptNumber, double unitRandom)
    {
        if (failedAttemptNumber < 1) throw new ArgumentOutOfRangeException(nameof(failedAttemptNumber));
        if (!double.IsFinite(unitRandom) || unitRandom is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(unitRandom));
        var ceiling = MaxDelay.TotalSeconds;
        var seconds = Backoff == BackupBackoffStrategy.Fixed
            ? InitialDelay.TotalSeconds
            : Math.Min(ceiling, InitialDelay.TotalSeconds * Math.Pow(2, failedAttemptNumber - 1));
        seconds = Math.Min(ceiling, seconds) * (1 - Jitter * unitRandom);
        return TimeSpan.FromSeconds(seconds);
    }
}
