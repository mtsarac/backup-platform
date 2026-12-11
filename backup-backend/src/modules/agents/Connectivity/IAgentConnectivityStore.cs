using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Connectivity;

public sealed record HeartbeatWrite(
    AgentId AgentId, TenantId TenantId, DateTimeOffset At, string AgentVersion, int ProtocolMajor, int ProtocolMinor,
    AgentPlatform Platform, string? OsDescription, string? RuntimeVersion, string? CapabilityRevision);

public sealed record AgentConnectivityListItem(Agent Agent, AgentConnectivityRecord? Connectivity, DateTimeOffset? EnrolledAt = null);

public enum AgentConnectivityFilter
{
    All = 0,
    Online = 1,
    Offline = 2,
    Unknown = 3
}

public sealed record AgentConnectivitySummary(int Online, int Offline, int Unknown, int Disabled, int Revoked)
{
    public int Total => Online + Offline + Unknown + Disabled + Revoked;
}

public interface IAgentConnectivityStore
{
    Task RecordHeartbeatAsync(HeartbeatWrite write, CancellationToken cancellationToken);

    Task<bool> TouchAsync(
        AgentId agentId, TenantId tenantId, DateTimeOffset at, bool connected, TimeSpan coalescing, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentConnectivityListItem>> ListAsync(
        TenantId tenantId, DateTimeOffset now, TimeSpan offlineTimeout, AgentConnectivityFilter filter, CancellationToken cancellationToken);

    Task<AgentConnectivityListItem?> GetAsync(TenantId tenantId, AgentId agentId, CancellationToken cancellationToken);

    Task<AgentConnectivitySummary> SummarizeAsync(
        TenantId tenantId, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<AgentId, AgentStatus>> GetLifecycleAsync(
        IReadOnlyCollection<AgentId> agentIds, CancellationToken cancellationToken);
}
