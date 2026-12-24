using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Tenancy;

public sealed class TenantScopeContext(TenantId tenantId) : ITenantContext
{
    public TenantId TenantId { get; } = tenantId;
}
