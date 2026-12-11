using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Core.Connectivity;

public interface IAgentCapabilityClient
{
    Task<AgentBackendResult<AgentCapabilitySyncResponse>> SyncAsync(
        AgentLocalIdentity identity, AgentCapabilitySyncRequest request, CancellationToken cancellationToken);
}
