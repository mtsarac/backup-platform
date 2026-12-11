using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Tenancy;

public interface ITenantContext
{
    TenantId? TenantId { get; }
}
