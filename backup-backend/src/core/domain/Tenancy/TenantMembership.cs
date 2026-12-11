using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Tenancy;

public sealed class TenantMembership : ITenantOwned
{
    public TenantMembership(TenantId tenantId, UserId userId)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(userId);
        TenantId = tenantId;
        UserId = userId;
    }

    public TenantId TenantId { get; }
    public UserId UserId { get; }
}
