using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Storage;

public interface ILocalAgentOwnership
{
    Task<bool> BelongsToTenantAsync(TenantId tenantId, Guid agentId, CancellationToken cancellationToken);
}
