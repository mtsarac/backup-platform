using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BackupPlatform.Infrastructure.Persistence;

public sealed class PlatformDbContextFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(PlatformConnectionString.MigrationVariable)
            ?? Environment.GetEnvironmentVariable(PlatformConnectionString.RuntimeVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"Set {PlatformConnectionString.MigrationVariable} (the owning role) or {PlatformConnectionString.RuntimeVariable} externally before running EF tooling.");
        }
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(PlatformConnectionString.WithoutRemovedMultiplexingOptions(connectionString)).Options;
        return new PlatformDbContext(options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public TenantId? TenantId => null;
    }
}
