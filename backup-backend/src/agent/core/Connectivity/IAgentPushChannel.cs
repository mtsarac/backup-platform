using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Core.Connectivity;

public sealed class AgentPushConnectResult
{
    private AgentPushConnectResult(AgentBackendFailure? failure) => Failure = failure;

    public static AgentPushConnectResult Connected { get; } = new(null);

    public bool IsConnected => Failure is null;

    public AgentBackendFailure? Failure { get; }

    public static AgentPushConnectResult Failed(AgentBackendFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new AgentPushConnectResult(failure);
    }
}

public interface IAgentPushChannelListener
{
    void OnPollHint(AgentPollHint hint);

    void OnProtocolNotice(AgentProtocolNotice notice);

    void OnReconnecting(AgentBackendFailure? reason);

    void OnReconnected();

    void OnClosed(AgentBackendFailure? failure);
}

public interface IAgentPushChannel : IAsyncDisposable
{
    Task<AgentPushConnectResult> ConnectAsync(AgentLocalIdentity identity, IAgentPushChannelListener listener, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}
