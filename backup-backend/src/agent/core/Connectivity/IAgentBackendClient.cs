using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Core.Connectivity;

public interface IAgentBackendClient
{
    Uri BackendBaseUri { get; }

    Task<AgentBackendResult<AgentHeartbeatResponse>> SendHeartbeatAsync(AgentLocalIdentity identity, AgentHeartbeatRequest request, CancellationToken cancellationToken);

    Task<AgentBackendResult<AgentPollResponse>> PollAsync(AgentLocalIdentity identity, string? cursor, CancellationToken cancellationToken);
}
