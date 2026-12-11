using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Tenancy;

public interface ITenantOwned
{
    TenantId TenantId { get; }
}
