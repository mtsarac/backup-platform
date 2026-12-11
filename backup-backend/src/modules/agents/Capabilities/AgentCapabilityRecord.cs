using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Agents.Capabilities;

public sealed class AgentCapabilityRecord : ITenantOwned
{
    private AgentCapabilityRecord()
    {
        AgentId = null!;
        TenantId = null!;
        Identifier = null!;
        Revision = null!;
    }

    public AgentCapabilityRecord(
        AgentId agentId, TenantId tenantId, string identifier, CapabilitySupport support, string? metadataJson, string revision, DateTimeOffset reportedAt)
    {
        AgentId = agentId;
        TenantId = tenantId;
        Identifier = identifier;
        Support = support;
        MetadataJson = metadataJson;
        Revision = revision;
        ReportedAt = reportedAt;
    }

    public AgentId AgentId { get; private set; }
    public TenantId TenantId { get; private set; }
    public string Identifier { get; private set; }
    public CapabilitySupport Support { get; private set; }
    public string? MetadataJson { get; private set; }
    public string Revision { get; private set; }
    public DateTimeOffset ReportedAt { get; private set; }
}
