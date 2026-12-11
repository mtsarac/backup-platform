using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
namespace BackupPlatform.Application.Identity;

public interface IUserAccessStore
{
    Task<UserProfile?> GetUserAsync(UserId userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<TenantAccess>> ListTenantsAsync(UserId userId, CancellationToken cancellationToken);
    Task<TenantAccess?> GetMembershipAsync(UserId userId, TenantId tenantId, CancellationToken cancellationToken);
    Task<bool> IsPlatformAdminAsync(UserId userId, CancellationToken cancellationToken);
}

public sealed record UserProfile(UserId UserId, string DisplayName, UserRole Role);
