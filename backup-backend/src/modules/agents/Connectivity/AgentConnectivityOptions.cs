namespace BackupPlatform.Agents.Connectivity;

public sealed class AgentConnectivityOptions
{
    public static readonly TimeSpan MinimumHeartbeatInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaximumHeartbeatInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MinimumPollInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaximumPollInterval = TimeSpan.FromMinutes(10);
    public const int MinimumHeartbeatsPerTimeout = 3;

    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan OfflineTimeout { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan SeenWriteCoalescing { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan ConnectionAuditInterval { get; init; } = TimeSpan.FromSeconds(30);

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (HeartbeatInterval < MinimumHeartbeatInterval || HeartbeatInterval > MaximumHeartbeatInterval)
        {
            problems.Add($"HeartbeatInterval must be between {MinimumHeartbeatInterval} and {MaximumHeartbeatInterval}.");
        }
        if (OfflineTimeout < HeartbeatInterval * MinimumHeartbeatsPerTimeout)
        {
            problems.Add($"OfflineTimeout must be at least {MinimumHeartbeatsPerTimeout} times HeartbeatInterval so a few missed heartbeats do not flap the state.");
        }
        if (PollInterval < MinimumPollInterval || PollInterval > MaximumPollInterval)
        {
            problems.Add($"PollInterval must be between {MinimumPollInterval} and {MaximumPollInterval}.");
        }
        if (SeenWriteCoalescing < TimeSpan.Zero || SeenWriteCoalescing >= OfflineTimeout)
        {
            problems.Add("SeenWriteCoalescing must be non-negative and shorter than OfflineTimeout.");
        }
        if (ConnectionAuditInterval < TimeSpan.FromSeconds(1))
        {
            problems.Add("ConnectionAuditInterval must be at least one second.");
        }
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0)
        {
            throw new InvalidOperationException("Invalid agent connectivity configuration: " + string.Join(" ", problems));
        }
    }
}
