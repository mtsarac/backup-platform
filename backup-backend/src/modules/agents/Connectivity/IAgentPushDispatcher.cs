using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Connectivity;

public interface IAgentPushDispatcher
{
    Task<bool> TrySendPollHintAsync(AgentId agentId, string reason, CancellationToken cancellationToken);

    Task DisconnectAsync(AgentId agentId, CancellationToken cancellationToken);

    IReadOnlyCollection<AgentId> ConnectedAgents { get; }
}

public sealed class NullAgentPushDispatcher : IAgentPushDispatcher
{
    public Task<bool> TrySendPollHintAsync(AgentId agentId, string reason, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task DisconnectAsync(AgentId agentId, CancellationToken cancellationToken) => Task.CompletedTask;

    public IReadOnlyCollection<AgentId> ConnectedAgents => [];
}
