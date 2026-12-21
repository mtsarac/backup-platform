namespace BackupPlatform.Api.Monitoring;

public sealed class MonitoringOptions
{
    public const int DefaultSilentAgentAfterMinutes = 15;

    public int SilentAgentAfterMinutes { get; set; } = DefaultSilentAgentAfterMinutes;

    public TimeSpan SilentAgentAfter => TimeSpan.FromMinutes(SilentAgentAfterMinutes);

    public void ThrowIfInvalid()
    {
        if (SilentAgentAfterMinutes <= 0)
        {
            throw new InvalidOperationException($"Monitoring:SilentAgentAfterMinutes must be greater than zero (was {SilentAgentAfterMinutes}).");
        }
    }
}
