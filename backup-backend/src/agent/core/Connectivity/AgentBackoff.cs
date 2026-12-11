namespace BackupPlatform.Agent.Core.Connectivity;

public sealed class AgentBackoff
{
    public const double IntervalJitterFraction = 0.1;

    private readonly Func<double> _retryRandom;
    private readonly Func<double> _intervalRandom;

    public AgentBackoff(TimeSpan baseDelay, TimeSpan maxDelay, Func<double>? random = null)
        : this(baseDelay, maxDelay, random ?? Random.Shared.NextDouble, null)
    {
    }

    internal AgentBackoff(TimeSpan baseDelay, TimeSpan maxDelay, Func<double> retryRandom, Func<double>? intervalRandom)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(baseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDelay, baseDelay);
        BaseDelay = baseDelay;
        MaxDelay = maxDelay;
        _retryRandom = retryRandom;
        _intervalRandom = intervalRandom ?? retryRandom;
    }

    public TimeSpan BaseDelay { get; }

    public TimeSpan MaxDelay { get; }

    public TimeSpan GetCeiling(int retryCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(retryCount);
        var scaled = BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(retryCount, 62));
        return scaled >= MaxDelay.TotalMilliseconds ? MaxDelay : TimeSpan.FromMilliseconds(scaled);
    }

    public TimeSpan GetDelay(int retryCount) => GetCeiling(retryCount) * Math.Clamp(_retryRandom(), 0d, 1d);

    public TimeSpan AddJitter(TimeSpan interval) => interval + (interval * (IntervalJitterFraction * Math.Clamp(_intervalRandom(), 0d, 1d)));
}
