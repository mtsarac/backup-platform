using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Identity;

public sealed class PostgreSqlUserAccessStore(DbContextOptions<PlatformDbContext> options) : IUserAccessStore
{
    public async Task<UserProfile?> GetUserAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Users.Where(user => user.Id == userId)
            .Select(user => new UserProfile(user.Id, user.DisplayName, user.Role)).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TenantAccess>> ListTenantsAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateForUser(options, userId);
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null || user.Role == UserRole.PlatformAdmin) return [];
        return await (from membership in context.TenantMemberships
                      join tenant in context.Tenants on membership.TenantId equals tenant.Id
                      where membership.UserId == userId && tenant.DeletionRequestedAt == null
                      orderby tenant.Name, tenant.Id
                      select new TenantAccess(tenant.Id, tenant.Name)).ToListAsync(cancellationToken);
    }

    public async Task<TenantAccess?> GetMembershipAsync(UserId userId, TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.CreateForUser(options, userId);
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null || user.Role == UserRole.PlatformAdmin) return null;
        return await (from membership in context.TenantMemberships
                      join tenant in context.Tenants on membership.TenantId equals tenant.Id
                      where membership.UserId == userId && membership.TenantId == tenantId && tenant.DeletionRequestedAt == null
                      select new TenantAccess(tenant.Id, tenant.Name)).SingleOrDefaultAsync(cancellationToken);
    }
    internal static Task<bool> HasOnlyDeletingTenantsAsync(PlatformDbContext context, UserId userId, CancellationToken cancellationToken) =>
        context.Users.AnyAsync(user => user.Id == userId && user.Role != UserRole.PlatformAdmin &&
            context.TenantMemberships.Any(membership => membership.UserId == user.Id) &&
            !context.TenantMemberships.Any(membership => membership.UserId == user.Id &&
                context.Tenants.Any(tenant => tenant.Id == membership.TenantId && tenant.DeletionRequestedAt == null)), cancellationToken);

    internal static async Task<bool> HasNoOtherTenantAdminAsync(PlatformDbContext context, UserId userId, CancellationToken cancellationToken)
    {
        var tenantIds = await context.TenantMemberships.Where(membership => membership.UserId == userId).Select(membership => membership.TenantId).ToListAsync(cancellationToken);
        foreach (var tenantId in tenantIds)
        {
            var otherAdmins = await context.Users.CountAsync(user => user.Id != userId && user.Role == UserRole.UserAdmin
                && !user.IsManuallyDisabled && !user.IsSecurityDisabled && !user.IsNoMembershipDisabled && user.DeletionRequestedAt == null
                && context.TenantMemberships.Any(membership => membership.UserId == user.Id && membership.TenantId == tenantId), cancellationToken);
            if (otherAdmins == 0) return true;
        }
        return false;
    }

    internal static Task<int> DeleteMembershipsAsync(PlatformDbContext context, UserId userId, CancellationToken cancellationToken) =>
        context.TenantMemberships.Where(membership => membership.UserId == userId).ExecuteDeleteAsync(cancellationToken);

    public async Task<bool> IsPlatformAdminAsync(UserId userId, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Users.AnyAsync(admin => admin.Id == userId && admin.Role == UserRole.PlatformAdmin, cancellationToken);
    }
}
