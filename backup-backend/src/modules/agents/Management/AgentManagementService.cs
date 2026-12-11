using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Management;

public sealed record AgentRevoked(AgentId AgentId, TenantId TenantId, UserId RevokedBy, bool Changed, DateTimeOffset At);

public sealed class AgentManagementService(IAgentRegistryStore store, TimeProvider timeProvider, IAgentPushDispatcher pushDispatcher)
{
    public async Task<AgentRevoked?> RevokeAsync(TenantId tenantId, AgentId agentId, UserId actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(actor);
        var now = timeProvider.GetUtcNow();
        var commit = await store.RevokeAgentAsync(tenantId, agentId, actor, now, cancellationToken).ConfigureAwait(false);
        if (commit is null)
        {
            return null;
        }
        await pushDispatcher.DisconnectAsync(agentId, cancellationToken).ConfigureAwait(false);
        return new AgentRevoked(agentId, tenantId, actor, commit.Changed, now);
    }
}
