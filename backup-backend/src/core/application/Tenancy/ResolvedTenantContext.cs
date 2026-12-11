using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Tenancy;

public sealed class ResolvedTenantContext : ITenantContext
{
    public ResolvedTenantContext(TenantAccess membership)
    {
        ArgumentNullException.ThrowIfNull(membership);
        Membership = membership;
    }

    public TenantAccess Membership { get; }
    public TenantId TenantId => Membership.TenantId;
}
