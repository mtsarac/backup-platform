using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class TenantRowLevelSecurityIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly Guid TenantOne = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid TenantTwo = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Fact]
    public void TheInventoryNamesTheSensitiveRowsAndTheSharedPlatformRows()
    {
        foreach (var table in new[] { "backup_runs", "backup_replicas", "backup_artifacts", "storage_connections", "restore_operations" })
            Assert.Equal(MappedTableAccess.TenantPolicy, MappedTableInventory.For(table).Access);
        foreach (var table in new[] { "users", "user_sessions", "plans" })
            Assert.Equal(MappedTableAccess.SharedPlatform, MappedTableInventory.For(table).Access);
        foreach (var entry in MappedTableInventory.Tables)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Policy));
            Assert.False(string.IsNullOrWhiteSpace(entry.AuthorizationBasis));
        }
    }

    [Fact]
    public async Task TheInventoryClassifiesEveryDatabaseTable()
    {
        await using var connection = await OpenRuntimeAsync();
        await using var command = new NpgsqlCommand("""
            SELECT relation.relname
            FROM pg_class relation
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relkind IN ('r', 'p')
              AND relation.relname <> '__EFMigrationsHistory'
            ORDER BY relation.relname
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var tables = new List<string>();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        Assert.Equal(tables, MappedTableInventory.Tables.Select(entry => entry.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task NoTenantSettingReturnsNoTenantPolicyRows()
    {
        await SeedWrapKeysAsync();
        await using var connection = await OpenRuntimeAsync();
        Assert.Empty(await VisibleAsync(connection, null, false));
    }

    [Fact]
    public async Task AnotherTenantsRowsAreInvisibleAndWritesToThemAreRefused()
    {
        await SeedWrapKeysAsync();
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal([TenantOne.ToString("D")], await VisibleAsync(connection, TenantOne, false));

        Assert.Equal(0, await WriteAsync(connection, TenantOne, false, $"UPDATE public.\"tenant_wrap_keys\" SET \"Version\" = 9 WHERE \"TenantId\" = '{TenantTwo}'"));
        Assert.Equal(0, await WriteAsync(connection, TenantOne, false, $"DELETE FROM public.\"tenant_wrap_keys\" WHERE \"TenantId\" = '{TenantTwo}'"));

        var insert = await DeniedAsync(connection, TenantOne, false, InsertSql(TenantTwo, 4, new string('c', 32), "Active"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);

        var move = await DeniedAsync(connection, TenantOne, false, $"UPDATE public.\"tenant_wrap_keys\" SET \"TenantId\" = '{TenantTwo}' WHERE \"TenantId\" = '{TenantOne}'");
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, move.SqlState);

        Assert.Equal(1, await WriteAsync(connection, TenantOne, false, $"DELETE FROM public.\"tenant_wrap_keys\" WHERE \"TenantId\" = '{TenantOne}'"));
        Assert.Equal(1, await WriteAsync(connection, TenantOne, false, InsertSql(TenantOne, 5, new string('d', 32), "DecryptOnly")));
    }

    [Fact]
    public async Task ThePlatformOperationReadsAcrossTenants()
    {
        await SeedWrapKeysAsync();
        await using var connection = await OpenRuntimeAsync();
        var visible = await VisibleAsync(connection, null, true);
        Assert.Contains(TenantOne.ToString("D"), visible);
        Assert.Contains(TenantTwo.ToString("D"), visible);
    }

    [Fact]
    public async Task SharedPlatformRowsKeepTheirAccess()
    {
        await using var connection = await OpenRuntimeAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM public.\"plans\"", connection);
        Assert.True((long)(await command.ExecuteScalarAsync())! > 0);
    }

    [Fact]
    public async Task StartupRefusesATenantPolicyTableWithRowLevelSecurityDisabled()
    {
        await WithOwnerSqlAsync("ALTER TABLE public.\"backup_shares\" DISABLE ROW LEVEL SECURITY",
            "ALTER TABLE public.\"backup_shares\" ENABLE ROW LEVEL SECURITY",
            "has row level security disabled");
    }

    [Fact]
    public async Task StartupRefusesATenantPolicyTableWithRowLevelSecurityNotForced()
    {
        await WithOwnerSqlAsync("ALTER TABLE public.\"backup_shares\" NO FORCE ROW LEVEL SECURITY",
            "ALTER TABLE public.\"backup_shares\" FORCE ROW LEVEL SECURITY",
            "has row level security not forced");
    }

    [Fact]
    public async Task StartupRefusesATenantPolicyTableMissingItsExpectedPolicy()
    {
        await WithOwnerSqlAsync("DROP POLICY tenant_read ON public.\"backup_shares\"",
            $"CREATE POLICY tenant_read ON public.\"backup_shares\" FOR SELECT USING ({TenantPolicyConvention.ReadPredicate("backup_shares")})",
            "is missing its expected policy \"tenant_read\"");
    }

    [Fact]
    public async Task StartupRefusesAnUnexpectedPolicyOnATenantPolicyTable()
    {
        await WithOwnerSqlAsync("CREATE POLICY hand_written ON public.\"backup_shares\" FOR SELECT USING (true)",
            "DROP POLICY hand_written ON public.\"backup_shares\"",
            "has an unexpected policy \"hand_written\"");
    }

    [Fact]
    public async Task StartupRefusesAWidenedPolicyThatKeepsBothSettings()
    {
        var predicate = TenantPolicyConvention.ReadPredicate("backup_shares");
        await WithOwnerSqlAsync($"ALTER POLICY tenant_read ON public.\"backup_shares\" USING (true OR {predicate})",
            $"ALTER POLICY tenant_read ON public.\"backup_shares\" USING ({predicate})",
            "read policy expression differs from the expected tenant scope");
    }

    [Fact]
    public async Task StartupRefusesAWidenedWriteUsingPolicy()
    {
        var predicate = TenantPolicyConvention.ReadPredicate("backup_shares");
        await WithOwnerSqlAsync($"ALTER POLICY tenant_write ON public.\"backup_shares\" USING (true OR {predicate})",
            $"ALTER POLICY tenant_write ON public.\"backup_shares\" USING ({predicate})",
            "write policy expression differs from the expected tenant scope");
    }

    [Fact]
    public async Task StartupRefusesAWidenedWriteCheckPolicy()
    {
        var predicate = TenantPolicyConvention.ReadPredicate("backup_shares");
        await WithOwnerSqlAsync($"ALTER POLICY tenant_write ON public.\"backup_shares\" WITH CHECK (true OR {predicate})",
            $"ALTER POLICY tenant_write ON public.\"backup_shares\" WITH CHECK ({predicate})",
            "write policy expression differs from the expected tenant scope");
    }

    [Fact]
    public async Task StartupRefusesAWidenedUpdatePolicy()
    {
        var predicate = TenantPolicyConvention.UpdatePredicate("user_notifications")!;
        await WithOwnerSqlAsync($"ALTER POLICY tenant_update ON public.\"user_notifications\" USING (true OR {predicate})",
            $"ALTER POLICY tenant_update ON public.\"user_notifications\" USING ({predicate})",
            "policy \"tenant_update\" expression differs from the expected tenant scope");
    }

    [Fact]
    public async Task StartupRefusesAMissingRuntimeGrant()
    {
        await WithOwnerSqlAsync("REVOKE UPDATE ON public.\"backup_shares\" FROM backup_platform_runtime",
            "GRANT UPDATE ON public.\"backup_shares\" TO backup_platform_runtime",
            "is missing the UPDATE grant");
    }

    [Fact]
    public async Task StartupRefusesATableWideUpdateGrantOnUserNotifications()
    {
        await WithOwnerSqlAsync("GRANT UPDATE ON public.\"user_notifications\" TO backup_platform_runtime",
            "REVOKE UPDATE ON public.\"user_notifications\" FROM backup_platform_runtime; GRANT UPDATE (\"ReadAt\", \"EmailHandledAt\", \"RecognizedAt\") ON public.\"user_notifications\" TO backup_platform_runtime",
            "has a table wide UPDATE grant on table \"public.user_notifications\"");
    }

    [Fact]
    public async Task StartupRefusesAMissingColumnUpdateGrant()
    {
        await WithOwnerSqlAsync("REVOKE UPDATE (\"RecognizedAt\") ON public.\"user_notifications\" FROM backup_platform_runtime",
            "GRANT UPDATE (\"RecognizedAt\") ON public.\"user_notifications\" TO backup_platform_runtime",
            "is missing the UPDATE grant on column \"user_notifications.RecognizedAt\"");
    }

    [Fact]
    public async Task StartupRefusesAMappedTableMissingFromTheInventory()
    {
        await using var connection = await OpenRuntimeAsync();
        var mapped = MappedTableInventory.Tables.Select(entry => entry.Name).Append("inventory_ghost").ToArray();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(connection, mapped));
        Assert.Contains("mapped table \"inventory_ghost\" is missing from the inventory", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupRefusesWhenTheRuntimeRoleHasNoTempPrivilege()
    {
        var database = new NpgsqlConnectionStringBuilder(fixture.ConnectionString).Database!;
        await fixture.ExecuteAsync($"REVOKE TEMP ON DATABASE \"{database}\" FROM PUBLIC");
        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(fixture.ConnectionString));
            Assert.Contains("has no TEMP privilege", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.ExecuteAsync($"GRANT TEMP ON DATABASE \"{database}\" TO PUBLIC");
        }
    }

    [Fact]
    public async Task StartupRefusesARealRawSqlTableMissingFromTheInventory()
    {
        await fixture.ExecuteAsync("CREATE TABLE public.inventory_ghost (\"Id\" uuid PRIMARY KEY, \"TenantId\" uuid NOT NULL)");
        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(fixture.ConnectionString));
            Assert.Contains("mapped table \"inventory_ghost\" is missing from the inventory", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.ExecuteAsync("DROP TABLE public.inventory_ghost");
        }
    }

    [Fact]
    public async Task StartupReportsAMissingPublicSchemaUsageBeforeThePolicyProbe()
    {
        await fixture.ExecuteAsync("REVOKE USAGE ON SCHEMA public FROM PUBLIC, backup_platform_runtime");
        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(fixture.ConnectionString));
            Assert.Contains("is missing the USAGE grant on schema \"public\"", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.ExecuteAsync("GRANT USAGE ON SCHEMA public TO PUBLIC, backup_platform_runtime");
        }
    }

    private async Task WithOwnerSqlAsync(string change, string restore, string expected)
    {
        await fixture.ExecuteAsync(change);
        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRuntimeRolePosture.ValidateAsync(fixture.ConnectionString));
            Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.ExecuteAsync(restore);
        }
    }

    private async Task SeedWrapKeysAsync()
    {
        await using var owner = fixture.CreateOwnerContext();
        if (!await owner.Tenants.AnyAsync(tenant => tenant.Id == new TenantId(TenantOne)))
            owner.Tenants.Add(new Tenant(new TenantId(TenantOne), "RLS tenant one"));
        if (!await owner.Tenants.AnyAsync(tenant => tenant.Id == new TenantId(TenantTwo)))
            owner.Tenants.Add(new Tenant(new TenantId(TenantTwo), "RLS tenant two"));
        if (!await owner.Set<TenantWrapKey>().AnyAsync(key => key.TenantId == new TenantId(TenantOne)))
            owner.Set<TenantWrapKey>().Add(new TenantWrapKey(KeyOf(TenantOne), new TenantId(TenantOne), 1, new string('a', 32), [1], "rls-secret-one", DateTimeOffset.UtcNow));
        if (!await owner.Set<TenantWrapKey>().AnyAsync(key => key.TenantId == new TenantId(TenantTwo)))
            owner.Set<TenantWrapKey>().Add(new TenantWrapKey(KeyOf(TenantTwo), new TenantId(TenantTwo), 1, new string('b', 32), [2], "rls-secret-two", DateTimeOffset.UtcNow));
        await owner.SaveChangesAsync();
    }

    private static Guid KeyOf(Guid tenant) => tenant == TenantOne
        ? Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa")
        : Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");

    private static string InsertSql(Guid tenant, int version, string keyId, string state) =>
        $"INSERT INTO public.\"tenant_wrap_keys\" (\"Id\", \"TenantId\", \"Version\", \"KeyId\", \"PublicKeySpki\", \"SecretReference\", \"State\", \"CreatedAt\") " +
        $"VALUES ('{Guid.NewGuid()}', '{tenant}', {version}, '{keyId}', '\\x01', 'rls-secret', '{state}', now())";

    private async Task<NpgsqlConnection> OpenRuntimeAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task SetScopeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid? tenant, bool platform)
    {
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true), set_config('app.platform_operation', @platform, true)", connection, transaction);
        command.Parameters.AddWithValue("tenant", tenant?.ToString("D") ?? string.Empty);
        command.Parameters.AddWithValue("platform", platform ? "on" : string.Empty);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string[]> VisibleAsync(NpgsqlConnection connection, Guid? tenant, bool platform)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand("SELECT \"TenantId\"::text FROM public.\"tenant_wrap_keys\" ORDER BY 1", connection, transaction);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return rows.ToArray();
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<int> WriteAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<PostgresException> DeniedAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }
}
