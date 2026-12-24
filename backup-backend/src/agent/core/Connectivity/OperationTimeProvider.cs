namespace BackupPlatform.Agent.Core.Connectivity;

internal sealed class OperationTimeProvider(TimeProvider source) : TimeProvider
{
    private readonly DateTimeOffset _startedAt = source.GetUtcNow();
    private readonly long _startStamp = source.GetTimestamp();

    public override DateTimeOffset GetUtcNow() => _startedAt + source.GetElapsedTime(_startStamp);

    public override TimeZoneInfo LocalTimeZone => source.LocalTimeZone;

    public override long TimestampFrequency => source.TimestampFrequency;

    public override long GetTimestamp() => source.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        source.CreateTimer(callback, state, dueTime, period);
}
