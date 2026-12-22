using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class PostgreSqlFixture : IAsyncLifetime
{
    internal const int DatabaseDdlTimeoutSeconds = 300;
    internal const string OwnerRole = "backup_platform_owner";
    internal const string RuntimeRole = "backup_platform_runtime";
    internal const string OwnerPassword = "backup_platform_owner_password";
    internal const string RuntimePassword = "backup_platform_runtime_password";
    internal const int MaxPoolSize = 50;
    internal const int PoolIdleLifetimeSeconds = 30;
    internal const int PoolPruningIntervalSeconds = 5;

    private static readonly Lazy<PostgreSqlTemplateDatabase> Template = new(() => new(GetAdministrativeConnectionString()));
    private readonly PostgreSqlTemplateDatabase? _template;

    static PostgreSqlFixture()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (!Template.IsValueCreated) return;
            try { Template.Value.Dispose(); }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"PostgreSQL test template cleanup failed ({exception.GetType().Name}).");
            }
        };
    }

    public PostgreSqlFixture() { }
    internal PostgreSqlFixture(PostgreSqlTemplateDatabase template) => _template = template;

    private readonly string _databaseName = $"backup_platform_tests_{Guid.NewGuid():N}";
    private string? _administrativeConnectionString;
    private bool _databaseCreated;
    private DbContextOptions<PlatformDbContext>? _options;
    private DbContextOptions<PlatformDbContext>? _ownerOptions;
    private string? _connectionString;
    private string? _ownerConnectionString;

    public string ConnectionString => _connectionString
        ?? throw new InvalidOperationException("The PostgreSQL fixture has not been initialized.");

    public string OwnerConnectionString => _ownerConnectionString
        ?? throw new InvalidOperationException("The PostgreSQL fixture has not been initialized.");

    public async Task InitializeAsync()
    {
        var template = _template ?? Template.Value;
        var templateName = await template.GetDatabaseNameAsync();
        _administrativeConnectionString = template.AdministrativeConnectionString;
        var builder = new NpgsqlConnectionStringBuilder(_administrativeConnectionString) { Database = _databaseName };
        try
        {
            await using (var connection = new NpgsqlConnection(_administrativeConnectionString))
            {
                await connection.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\" TEMPLATE \"{templateName}\" OWNER \"{OwnerRole}\"", connection) { CommandTimeout = DatabaseDdlTimeoutSeconds };
                await create.ExecuteNonQueryAsync();
                await using var grant = new NpgsqlCommand($"GRANT CONNECT ON DATABASE \"{_databaseName}\" TO \"{RuntimeRole}\"", connection);
                await grant.ExecuteNonQueryAsync();
            }
            _databaseCreated = true;
            _ownerConnectionString = PooledConnectionString(builder.ConnectionString, OwnerRole, OwnerPassword);
            _connectionString = PooledConnectionString(builder.ConnectionString, RuntimeRole, RuntimePassword);
            _options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(ConnectionString).Options;
            _ownerOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(_ownerConnectionString).Options;
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public PlatformDbContext CreateContext(TenantId? tenantId) => CreateContext(new MutableTenantContext(tenantId));

    public PlatformDbContext CreateContext(ITenantContext tenantContext) => new(Options, tenantContext);

    public PlatformDbContext CreatePlatformContext() => PlatformOperationsDbContext.Create(Options);

    public PlatformDbContext CreateMigrationContext() => new(OwnerOptions, new MutableTenantContext(null));

    public PlatformDbContext CreateOwnerContext() => PlatformOperationsDbContext.Create(OwnerOptions);

    public async Task ExecuteAsync(string sql)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(_ownerConnectionString) { Pooling = false }.ConnectionString;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT set_config('app.platform_operation', 'on', false);\n{sql}", connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (!_databaseCreated)
        {
            return;
        }
        ClearPools();
        await using var connection = new NpgsqlConnection(_administrativeConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE \"{_databaseName}\" WITH (FORCE)", connection) { CommandTimeout = DatabaseDdlTimeoutSeconds };
        await command.ExecuteNonQueryAsync();
        _databaseCreated = false;
    }

    private void ClearPools()
    {
        if (_connectionString is not null)
        {
            using var runtime = new NpgsqlConnection(_connectionString);
            NpgsqlConnection.ClearPool(runtime);
        }
        if (_ownerConnectionString is not null)
        {
            using var owner = new NpgsqlConnection(_ownerConnectionString);
            NpgsqlConnection.ClearPool(owner);
        }
    }

    private static string PooledConnectionString(string connectionString, string role, string password) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            Username = role,
            Password = password,
            Pooling = true,
            MaxPoolSize = MaxPoolSize,
            ConnectionIdleLifetime = PoolIdleLifetimeSeconds,
            ConnectionPruningInterval = PoolPruningIntervalSeconds
        }.ConnectionString;

    public DbContextOptions<PlatformDbContext> Options => _options
        ?? throw new InvalidOperationException("The PostgreSQL fixture has not been initialized.");
    public DbContextOptions<PlatformDbContext> OwnerOptions => _ownerOptions
        ?? throw new InvalidOperationException("The PostgreSQL fixture has not been initialized.");

    internal static PostgreSqlTemplateDatabase SharedTemplate => Template.Value;

    internal static string GetAdministrativeConnectionString()
    {
        return new NpgsqlConnectionStringBuilder(TestContainers.PostgresAdministrativeConnectionString) { Pooling = false }.ConnectionString;
    }
}

internal sealed class PostgreSqlTemplateDatabase : IDisposable
{
    private readonly string _databaseName = $"backup_platform_template_{Guid.NewGuid():N}";
    private readonly Lazy<Task<string>> _initialization;
    private readonly object _gate = new();
    private volatile bool _databaseCreated;
    private bool _disposed;

    internal PostgreSqlTemplateDatabase(string administrativeConnectionString)
    {
        AdministrativeConnectionString = new NpgsqlConnectionStringBuilder(administrativeConnectionString) { Pooling = false }.ConnectionString;
        _initialization = new(CreateAsync, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    internal string AdministrativeConnectionString { get; }

    internal Task<string> GetDatabaseNameAsync()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _initialization.Value;
        }
    }

    private async Task<string> CreateAsync()
    {
        try
        {
            await EnsureRolesAsync();
            await using (var connection = new NpgsqlConnection(AdministrativeConnectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\" OWNER \"{PostgreSqlFixture.OwnerRole}\"", connection);
                await command.ExecuteNonQueryAsync();
                _databaseCreated = true;
            }
            var builder = new NpgsqlConnectionStringBuilder(AdministrativeConnectionString)
            {
                Database = _databaseName,
                Username = PostgreSqlFixture.OwnerRole,
                Password = PostgreSqlFixture.OwnerPassword
            };
            var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(builder.ConnectionString).Options;
            await using (var context = new PlatformDbContext(options, new MutableTenantContext(null)))
                await context.Database.MigrateAsync();
            await using (var connection = new NpgsqlConnection(AdministrativeConnectionString))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand($"ALTER DATABASE \"{_databaseName}\" ALLOW_CONNECTIONS false", connection);
                await command.ExecuteNonQueryAsync();
            }
            return _databaseName;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private async Task EnsureRolesAsync()
    {
        const string roles = """
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'backup_platform_owner') THEN
                    CREATE ROLE backup_platform_owner LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS NOREPLICATION;
                END IF;
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'backup_platform_runtime') THEN
                    CREATE ROLE backup_platform_runtime LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOBYPASSRLS NOREPLICATION;
                END IF;
            END $$;
            """;
        await using var connection = new NpgsqlConnection(AdministrativeConnectionString);
        await connection.OpenAsync();
        await using (var command = new NpgsqlCommand(roles, connection))
            await command.ExecuteNonQueryAsync();
        await using var passwords = new NpgsqlCommand($"""
            ALTER ROLE backup_platform_owner PASSWORD '{PostgreSqlFixture.OwnerPassword}';
            ALTER ROLE backup_platform_runtime PASSWORD '{PostgreSqlFixture.RuntimePassword}';
            """, connection);
        await passwords.ExecuteNonQueryAsync();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_databaseCreated)
            {
                _disposed = true;
                return;
            }
            using var connection = new NpgsqlConnection(AdministrativeConnectionString);
            connection.Open();
            using var command = new NpgsqlCommand($"DROP DATABASE \"{_databaseName}\" WITH (FORCE)", connection) { CommandTimeout = PostgreSqlFixture.DatabaseDdlTimeoutSeconds };
            command.ExecuteNonQuery();
            _databaseCreated = false;
            _disposed = true;
        }
    }
}

public sealed class MutableTenantContext(TenantId? tenantId) : ITenantContext
{
    public TenantId? TenantId { get; set; } = tenantId;
}
