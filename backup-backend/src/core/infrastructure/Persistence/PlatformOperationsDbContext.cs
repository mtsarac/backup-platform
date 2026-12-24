using System.Data.Common;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Persistence;

public sealed class PlatformOperationsDbContext : PlatformDbContext
{
    private PlatformOperationsDbContext(DbContextOptions<PlatformDbContext> options) : base(options)
    {
    }

    public static PlatformOperationsDbContext Create(DbContextOptions<PlatformDbContext> options) => new(options);

    internal static PlatformOperationsDbContext CreateScoped(DbContextOptions<PlatformDbContext> options, TenantId tenantId) =>
        new(options) { SharedTenantId = tenantId };

    public static PlatformOperationsDbContext CreateForUser(DbContextOptions<PlatformDbContext> options, UserId userId)
    {
        if (userId.Value == Guid.Empty) throw new ArgumentException("A user scope needs a real user identifier.", nameof(userId));
        return new(options) { SharedUserId = userId };
    }

    internal static PlatformOperationsDbContext CreateSharing(DbContextOptions<PlatformDbContext> options, DbConnection connection, TenantId tenantId) =>
        new(new DbContextOptionsBuilder<PlatformDbContext>(options).UseNpgsql(connection).Options) { SharedTenantId = tenantId };
}
