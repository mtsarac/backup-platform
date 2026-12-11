using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Agents.Connectivity;

public sealed class AgentConnectivityRecord : ITenantOwned
{
    private AgentConnectivityRecord()
    {
        AgentId = null!;
        TenantId = null!;
    }

    public AgentId AgentId { get; private set; }
    public TenantId TenantId { get; private set; }
    public DateTimeOffset LastSeenAt { get; private set; }
    public DateTimeOffset? LastHeartbeatAt { get; private set; }
    public DateTimeOffset? LastConnectedAt { get; private set; }
    public string? ReportedAgentVersion { get; private set; }
    public int? ReportedProtocolMajor { get; private set; }
    public int? ReportedProtocolMinor { get; private set; }
    public AgentPlatform? ReportedPlatform { get; private set; }
    public string? ReportedOsDescription { get; private set; }
    public string? ReportedRuntimeVersion { get; private set; }
    public string? CapabilityRevision { get; private set; }
}
