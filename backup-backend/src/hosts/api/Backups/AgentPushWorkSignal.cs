using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Backups;

public sealed class AgentPushWorkSignal(IAgentPushDispatcher push) : IBackupWorkSignal
{
    public async Task WorkAvailableAsync(AgentId agentId, CancellationToken cancellationToken) =>
        await push.TrySendPollHintAsync(agentId, "WorkAvailable", cancellationToken);
}
