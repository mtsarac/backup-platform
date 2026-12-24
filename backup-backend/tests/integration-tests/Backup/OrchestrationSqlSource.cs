using Microsoft.Data.SqlClient;

namespace BackupPlatform.IntegrationTests.Backup;

internal sealed class OrchestrationSqlSource : IAsyncDisposable
{
    private readonly string _connectionString;
    private bool _created;
    public string DatabaseName { get; } = "bp_orchestration_" + Guid.NewGuid().ToString("N");
    public string Host { get; }
    public int Port { get; }

    public string User { get; }
    public string Password { get; }
    private const int SeedBatchRows = 8_000;
    private readonly int _rows;

    public OrchestrationSqlSource(int rows = 12000)
    {
        _rows = rows;
        var server = MsSqlServer.ForAgentHost;
        Host = server.Host;
        Port = server.Port;
        User = server.User;
        Password = server.Password;

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{Host},{Port}",
            UserID = User,
            Password = Password,
            InitialCatalog = "master", Encrypt = true, TrustServerCertificate = true, Pooling = false
        };
        _connectionString = builder.ConnectionString;
    }

    public async Task InitializeAsync()
    {
        await ExecuteAsync($"CREATE DATABASE [{DatabaseName}]", () => ExecuteAsync($"IF DB_ID(N'{DatabaseName}') IS NOT NULL DROP DATABASE [{DatabaseName}]"));
        _created = true;
        await ExecuteAsync($"""
            ALTER DATABASE [{DatabaseName}] SET RECOVERY SIMPLE;
            USE [{DatabaseName}];
            CREATE TABLE dbo.source_rows (id int IDENTITY PRIMARY KEY, payload varbinary(8000) NOT NULL);
            """);
        for (var inserted = 0; inserted < _rows; inserted += SeedBatchRows)
        {
            var batch = Math.Min(SeedBatchRows, _rows - inserted);
            await ExecuteAsync($"""
                USE [{DatabaseName}];
                INSERT dbo.source_rows(payload) SELECT TOP ({batch}) CRYPT_GEN_RANDOM(8000)
                FROM sys.all_objects a CROSS JOIN sys.all_objects b;
                """);
        }
    }

    public async Task<int> FullBackupCountAsync()
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM msdb.dbo.backupset WHERE database_name=@database AND type='D'";
        command.Parameters.AddWithValue("@database", DatabaseName);
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private Task ExecuteAsync(string sql, Func<Task>? beforeRetry = null) => SqlServerDeadlockRetry.RunAsync(async () =>
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 180;
        await command.ExecuteNonQueryAsync();
    }, beforeRetry);

    public async ValueTask DisposeAsync()
    {
        if (_created)
        {
            await ExecuteAsync($"ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}];");
            _created = false;
        }
    }
}
