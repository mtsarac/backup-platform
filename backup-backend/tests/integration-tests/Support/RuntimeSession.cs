using Npgsql;

namespace BackupPlatform.IntegrationTests;

internal static class RuntimeSession
{
    internal static async Task<NpgsqlConnection> OpenPlatformAsync(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT set_config('app.platform_operation', 'on', false)", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }
}
