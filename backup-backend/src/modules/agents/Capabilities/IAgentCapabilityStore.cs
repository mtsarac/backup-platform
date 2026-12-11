using BackupPlatform.Application.Agents;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Capabilities;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Capabilities;

public sealed record AgentCapabilityEntry(string Identifier, CapabilitySupport Support, IReadOnlyDictionary<string, string> Metadata);

public sealed record AgentCapabilitySnapshot(string Revision, DateTimeOffset ReportedAt, IReadOnlyList<AgentCapabilityEntry> Capabilities);

public enum ReplaceSnapshotOutcome
{
    Replaced = 1,
    Unchanged = 2,
    AgentNotFound = 3
}

public interface IAgentCapabilityStore
{
    Task<ReplaceSnapshotOutcome> ReplaceSnapshotAsync(
        AgentIdentity identity, string revision, IReadOnlyCollection<Capability> capabilities, DateTimeOffset now, CancellationToken cancellationToken);

    Task<string?> GetRevisionAsync(AgentIdentity identity, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<AgentId, AgentCapabilitySnapshot>> ListAsync(TenantId tenantId, CancellationToken cancellationToken);

    Task<AgentCapabilitySnapshot?> GetAsync(TenantId tenantId, AgentId agentId, CancellationToken cancellationToken);
}
