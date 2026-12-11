using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Application.Tenancy;

public sealed record TenantAccess(TenantId TenantId, string Name);
