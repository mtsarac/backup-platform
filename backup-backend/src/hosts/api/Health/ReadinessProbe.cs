using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Api.Health;

public sealed record HealthProbeSettings(string RuntimeConnectionString, string MigrationConnectionString);

public sealed class ReadinessProbe(PlatformDbContext database, HealthProbeSettings settings)
{
    private const int TimeoutSeconds = 5;

    public async Task<IReadOnlyList<HealthCheckResult>> RunAsync(CancellationToken cancellationToken) =>
    [
        await CheckAsync("database", DatabaseAsync, cancellationToken),
        await CheckAsync("migrations", MigrationsAsync, cancellationToken)
    ];

    private static async Task<HealthCheckResult> CheckAsync(string code, Func<CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        try
        {
            await check(cancellationToken);
            return new HealthCheckResult(code, "pass");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(code, "fail");
        }
    }

    private async Task DatabaseAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(settings.RuntimeConnectionString, cancellationToken);
        await using var command = new NpgsqlCommand("SELECT 1", connection) { CommandTimeout = TimeoutSeconds };
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private async Task MigrationsAsync(CancellationToken cancellationToken)
    {
        var pending = database.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        await using var connection = await OpenAsync(settings.MigrationConnectionString, cancellationToken);
        await using var command = new NpgsqlCommand("SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\"", connection) { CommandTimeout = TimeoutSeconds };
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            pending.Remove(reader.GetString(0));
        if (pending.Count > 0)
            throw new InvalidOperationException("Migrations are pending.");
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Timeout = TimeoutSeconds };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
