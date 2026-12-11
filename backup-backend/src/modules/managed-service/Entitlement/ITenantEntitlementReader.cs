using BackupPlatform.Domain.Identity;

namespace BackupPlatform.ManagedService.Entitlement;

public interface ITenantEntitlementReader
{
    Task<TenantEntitlement> GetAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);
}
