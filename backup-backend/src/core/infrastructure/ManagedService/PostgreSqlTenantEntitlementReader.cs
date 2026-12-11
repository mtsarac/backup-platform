using System.Linq.Expressions;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.ManagedService;

public sealed class PostgreSqlTenantEntitlementReader(DbContextOptions<PlatformDbContext> options) : ITenantEntitlementReader
{
    public async Task<TenantEntitlement> GetAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        await using var context = PlatformOperationsDbContext.Create(options);
        return await ResolveAsync(context, tenantId, now, cancellationToken);
    }

    internal static readonly Expression<Func<TenantSubscription, int>> OpenFirst =
        row => row.Status == SubscriptionStatus.Active || row.Status == SubscriptionStatus.Suspended ? 0 : 1;

    internal static async Task<TenantEntitlement> ResolveAsync(PlatformDbContext context, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var current = await context.TenantSubscriptions.AsNoTracking()
            .Where(row => row.TenantId == tenantId)
            .OrderBy(OpenFirst)
            .ThenByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var plan = current is null ? null : await context.Plans.AsNoTracking().SingleAsync(row => row.Id == current.PlanId, cancellationToken);
        return TenantEntitlement.Resolve(tenantId, current, plan, now);
    }
}
