using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class RuntimeRolePostureIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task AcceptsTheRestrictedRuntimeRole()
    {
        await DatabaseRuntimeRolePosture.ValidateAsync(fixture.ConnectionString);
    }

    [Fact]
    public async Task UnusedScheduleTablesDoNotRequireRuntimeGrants()
    {
        await using var connection = await OpenAdministrativeAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await ExecuteAsync(connection, """
            REVOKE USAGE ON SCHEMA quartz FROM backup_platform_runtime;
            REVOKE ALL ON ALL TABLES IN SCHEMA quartz FROM backup_platform_runtime;
            SET LOCAL ROLE backup_platform_runtime;
            """);
        await DatabaseRuntimeRolePosture.ValidateAsync(connection);
    }

    [Fact]
    public async Task RuntimeRoleCannotRunMigrationsOrDdl()
    {
        await using var context = fixture.CreatePlatformContext();
        var migration = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => context.Database.MigrateAsync());
        Assert.Equal("42501", migration.SqlState);
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var ddl = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => ExecuteAsync(connection, "CREATE TABLE runtime_ddl_refused (id integer)"));
        Assert.Equal("42501", ddl.SqlState);
    }

    [Fact]
    public void ApiStartupRefusesSuperuserRuntimeConnection()
    {
        var database = new NpgsqlConnectionStringBuilder(fixture.ConnectionString).Database;
        var administrative = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.GetAdministrativeConnectionString()) { Database = database }.ConnectionString;
        using var factory = new AuthApiFactory(administrative);
        var failure = Assert.ThrowsAny<Exception>(() => factory.CreateBrowser());
        Assert.Contains("is a superuser", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesSuperuserRuntimeRole()
    {
        await using var connection = await OpenAdministrativeAsync();
        var role = await CreateRoleAsync(connection, "SUPERUSER");
        try
        {
            await SetRoleAsync(connection, role);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection));
            Assert.Contains("is a superuser", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ResetAndDropAsync(connection, role);
        }
    }

    [Fact]
    public async Task RefusesSuperuserReachedThroughMembership()
    {
        await using var connection = await OpenAdministrativeAsync();
        var group = await CreateRoleAsync(connection, "SUPERUSER");
        var member = await CreateRoleAsync(connection, "");
        try
        {
            await ExecuteAsync(connection, $"GRANT \"{group}\" TO \"{member}\"");
            await SetRoleAsync(connection, member);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection));
            Assert.Contains("through membership", failure.Message, StringComparison.Ordinal);
            Assert.Contains("is a superuser", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ResetAndDropAsync(connection, member, group);
        }
    }

    [Fact]
    public async Task RefusesBypassReachedThroughMembership()
    {
        await using var connection = await OpenAdministrativeAsync();
        var group = await CreateRoleAsync(connection, "BYPASSRLS");
        var member = await CreateRoleAsync(connection, "");
        try
        {
            await ExecuteAsync(connection, $"GRANT \"{group}\" TO \"{member}\"");
            await SetRoleAsync(connection, member);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection));
            Assert.Contains("BYPASSRLS", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ResetAndDropAsync(connection, member, group);
        }
    }

    [Fact]
    public async Task RefusesRuntimeOwnedProtectedTable()
    {
        await using var connection = await OpenAdministrativeAsync();
        var role = await CreateRoleAsync(connection, "");
        var table = $"posture_owned_{Guid.NewGuid():N}";
        await ExecuteAsync(connection, $"CREATE TABLE public.\"{table}\" (id integer)");
        try
        {
            await ExecuteAsync(connection, $"ALTER TABLE public.\"{table}\" OWNER TO \"{role}\"");
            await SetRoleAsync(connection, role);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection));
            Assert.Contains($"owns table \"public.{table}\"", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ExecuteAsync(connection, "RESET ROLE");
            await ExecuteAsync(connection, $"DROP TABLE IF EXISTS public.\"{table}\"");
            await DropRolesAsync(connection, role);
        }
    }

    [Fact]
    public async Task RefusesExcessiveTablePrivilege()
    {
        await using var connection = await OpenAdministrativeAsync();
        var role = await CreateRoleAsync(connection, "");
        try
        {
            await ExecuteAsync(connection, $"GRANT TRUNCATE ON TABLE tenants TO \"{role}\"");
            await SetRoleAsync(connection, role);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection));
            Assert.Contains("unexpected privilege TRUNCATE on table \"public.tenants\"", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ExecuteAsync(connection, "RESET ROLE");
            await ExecuteAsync(connection, $"REVOKE TRUNCATE ON TABLE tenants FROM \"{role}\"");
            await DropRolesAsync(connection, role);
        }
    }

    [Fact]
    public async Task RefusesSchemaCreatePrivilege()
    {
        await using var connection = await OpenAdministrativeAsync();
        var role = await CreateRoleAsync(connection, "");
        var schema = $"posture_schema_{Guid.NewGuid():N}";
        await ExecuteAsync(connection, $"CREATE SCHEMA \"{schema}\"");
        try
        {
            await ExecuteAsync(connection, $"GRANT CREATE ON SCHEMA \"{schema}\" TO \"{role}\"");
            await SetRoleAsync(connection, role);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection));
            Assert.Contains($"unexpected privilege CREATE on schema \"{schema}\"", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await ExecuteAsync(connection, "RESET ROLE");
            await ExecuteAsync(connection, $"DROP SCHEMA \"{schema}\" CASCADE");
            await DropRolesAsync(connection, role);
        }
    }

    private async Task<NpgsqlConnection> OpenAdministrativeAsync()
    {
        var database = new NpgsqlConnectionStringBuilder(fixture.ConnectionString).Database;
        var connectionString = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.GetAdministrativeConnectionString()) { Database = database }.ConnectionString;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task<string> CreateRoleAsync(NpgsqlConnection connection, string attributes)
    {
        var name = $"bp_posture_{Guid.NewGuid():N}";
        await ExecuteAsync(connection, $"CREATE ROLE \"{name}\" LOGIN {attributes}");
        return name;
    }

    private static async Task SetRoleAsync(NpgsqlConnection connection, string role) =>
        await ExecuteAsync(connection, $"SET ROLE \"{role}\"");

    private static async Task ResetAndDropAsync(NpgsqlConnection connection, params string[] roles)
    {
        await ExecuteAsync(connection, "RESET ROLE");
        await DropRolesAsync(connection, roles);
    }

    private static async Task DropRolesAsync(NpgsqlConnection connection, params string[] roles)
    {
        foreach (var role in roles)
            await ExecuteAsync(connection, $"DROP ROLE IF EXISTS \"{role}\"");
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
