using BackupPlatform.Domain.Agents;

namespace BackupPlatform.Agents.Connectivity;

public enum AgentConnectivityState
{
    Unknown = 0,
    Online = 1,
    Offline = 2
}

public enum AgentOperationalStatus
{
    Unknown = 0,
    Online = 1,
    Offline = 2,
    Disabled = 3,
    Revoked = 4,
    VersionMismatch = 5
}

public static class AgentConnectivityEvaluator
{
    public static AgentConnectivityState Evaluate(DateTimeOffset? lastSeenAt, DateTimeOffset now, TimeSpan offlineTimeout)
    {
        if (lastSeenAt is null)
        {
            return AgentConnectivityState.Unknown;
        }
        return now - lastSeenAt.Value < offlineTimeout ? AgentConnectivityState.Online : AgentConnectivityState.Offline;
    }

    public static AgentOperationalStatus EvaluateOperational(
        AgentStatus lifecycle, AgentConnectivityState connectivity, bool? protocolSupported) => lifecycle switch
    {
        AgentStatus.Revoked => AgentOperationalStatus.Revoked,
        AgentStatus.Disabled => AgentOperationalStatus.Disabled,
        AgentStatus.PendingEnrollment => AgentOperationalStatus.Unknown,
        _ when protocolSupported == false => AgentOperationalStatus.VersionMismatch,
        _ => connectivity switch
        {
            AgentConnectivityState.Online => AgentOperationalStatus.Online,
            AgentConnectivityState.Offline => AgentOperationalStatus.Offline,
            _ => AgentOperationalStatus.Unknown
        }
    };
}
