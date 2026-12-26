using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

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
        return CreateMigrationContext(connectionString);
    }

    internal static PlatformDbContext CreateMigrationContext(string connectionString) =>
        PlatformDbContext.ForPlatformOperations(MigrationOptions(connectionString));

    internal static DbContextOptions<PlatformDbContext> MigrationOptions(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(PlatformConnectionString.WithPlatformDefaults(connectionString));
        builder.Options = string.IsNullOrWhiteSpace(builder.Options)
            ? DatabaseSessionSettings.MigrationConnectionOptions
            : $"{builder.Options.TrimEnd()} {DatabaseSessionSettings.MigrationConnectionOptions}";
        return new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(builder.ConnectionString).Options;
    }
}
