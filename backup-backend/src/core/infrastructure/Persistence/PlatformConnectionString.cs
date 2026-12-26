using System.Data.Common;
using Microsoft.Extensions.Configuration;

namespace BackupPlatform.Infrastructure.Persistence;

public static class PlatformConnectionString
{
    public const string RuntimeVariable = "BACKUP_PLATFORM_CONNECTION_STRING";
    public const string MigrationVariable = "BACKUP_PLATFORM_MIGRATION_CONNECTION_STRING";

    public static string WithPlatformDefaults(string connectionString)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        builder.Remove("Multiplexing");
        builder.Remove("WriteCoalescingBufferThresholdBytes");
        builder.Remove("Write Coalescing Buffer Threshold Bytes");
        if (!builder.ContainsKey("GSS Encryption Mode") && !builder.ContainsKey("GssEncryptionMode"))
            builder["GSS Encryption Mode"] = "Disable";
        return builder.ConnectionString;
    }

    public static string ResolveRuntime(IConfiguration configuration) =>
        Resolve(configuration, RuntimeVariable);

    public static string ResolveMigration(IConfiguration configuration) =>
        Resolve(configuration, MigrationVariable, RuntimeVariable);

    private static string Resolve(IConfiguration configuration, string variable, string? fallbackVariable = null)
    {
        var connectionString = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(connectionString) && fallbackVariable is not null)
            connectionString = Environment.GetEnvironmentVariable(fallbackVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = configuration.GetConnectionString("Platform");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException($"Configure {variable} or ConnectionStrings:Platform.");
        return WithPlatformDefaults(connectionString);
    }
}
