namespace BackupPlatform.Agent.Core.Connectivity;

public enum AgentChannelState
{
    Stopped,
    Connecting,
    Connected,
    Unauthorized,
    ProtocolIncompatible,
}

public sealed record AgentConnectivitySnapshot
{
    public AgentChannelState State { get; init; } = AgentChannelState.Stopped;

    public bool PollingActive { get; init; }

    public int ConsecutivePushFailures { get; init; }

    public int ConsecutiveHeartbeatFailures { get; init; }

    public int ConsecutivePollFailures { get; init; }

    public DateTimeOffset? LastSuccessfulHeartbeatUtc { get; init; }

    public DateTimeOffset? LastSuccessfulPollUtc { get; init; }

    public TimeSpan EffectiveHeartbeatInterval { get; init; }
}

public interface IAgentConnectivityStatus
{
    AgentConnectivitySnapshot Current { get; }

    event Action<AgentConnectivitySnapshot>? Changed;
}
