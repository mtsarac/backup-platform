namespace BackupPlatform.Agent.Core.Connectivity;

public sealed class ServerAlignedTimeProvider(TimeProvider local) : TimeProvider
{
    public static readonly TimeSpan MaximumRoundTrip = TimeSpan.FromSeconds(5);

    private long _offsetTicks;

    public TimeProvider Local => local;

    public TimeSpan Offset => TimeSpan.FromTicks(Volatile.Read(ref _offsetTicks));

    public override DateTimeOffset GetUtcNow() => local.GetUtcNow().AddTicks(Volatile.Read(ref _offsetTicks));

    public override TimeZoneInfo LocalTimeZone => local.LocalTimeZone;

    public override long TimestampFrequency => local.TimestampFrequency;

    public override long GetTimestamp() => local.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        local.CreateTimer(callback, state, dueTime, period);

    public bool Observe(DateTimeOffset serverTime, TimeSpan roundTrip)
    {
        if (roundTrip < TimeSpan.Zero || roundTrip > MaximumRoundTrip)
        {
            return false;
        }
        var localAtServer = local.GetUtcNow() - roundTrip / 2;
        Volatile.Write(ref _offsetTicks, (serverTime - localAtServer).Ticks);
        return true;
    }
}
