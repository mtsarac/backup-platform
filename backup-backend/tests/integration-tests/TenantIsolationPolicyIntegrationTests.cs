using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static BackupPlatform.IntegrationTests.BackupStoreHarness;

namespace BackupPlatform.IntegrationTests;

public sealed class TenantIsolationPolicyIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private static readonly DateTimeOffset T0 = BackupStoreHarness.T0;
    private readonly BackupStoreHarness _kit = new(fixture);

    [Fact]
    public async Task WorkflowTablesDenyEveryForeignOperation()
    {
        var (a, b) = await SeedWorkflowTenantsAsync();
        foreach (var table in new[] { "backup_jobs", "backup_runs", "backup_artifacts", "restore_operations", "storage_connections" })
            await AssertTableIsolationAsync(table, "TenantId", a.TenantId.Value, b.TenantId.Value);
        await ProveExposureWithoutPolicyAsync("backup_runs");
    }

    [Fact]
    public async Task RawTenantTablesAreProtectedByPolicy()
    {
        var (a, b) = await SeedWorkflowTenantsAsync();
        await SeedRawTablesAsync(a, b);
        foreach (var table in new[] { "agent_logs", "central_upload_sessions" })
            await AssertTableIsolationAsync(table, "TenantId", a.TenantId.Value, b.TenantId.Value);
        await ProveExposureWithoutPolicyAsync("agent_logs");
    }

    [Fact]
    public async Task WorkspaceTablesAreKeyedByTheirTenant()
    {
        var a = await _kit.AddTenantAsync();
        var b = await _kit.AddTenantAsync();
        await fixture.ExecuteAsync($"""
            INSERT INTO workspace_fences ("WorkspaceId", "AcquiredAt") VALUES ('{a.Value}', now()), ('{b.Value}', now());
            INSERT INTO workspace_mount_access ("WorkspaceId", "EnabledAt") VALUES ('{a.Value}', now()), ('{b.Value}', now());
            """);
        foreach (var table in new[] { "workspace_fences", "workspace_mount_access" })
            await AssertTableIsolationAsync(table, "WorkspaceId", a.Value, b.Value);
        await ProveExposureWithoutPolicyAsync("workspace_fences");
    }

    [Fact]
    public async Task PlatformCoordinationTablesArePlatformOnly()
    {
        await fixture.ExecuteAsync("""
            INSERT INTO backup_transfer_leases ("LockId", "OwnerId", "ExpiresAt") VALUES (4711, gen_random_uuid(), now() + interval '1 hour');
            INSERT INTO job_credential_claims ("Reference", "ClaimedAt") VALUES ('rls-credential-reference', now());
            """);
        var tenant = TenantId.New();
        await using var connection = await OpenRuntimeAsync();

        foreach (var table in new[] { "backup_transfer_leases", "job_credential_claims" })
        {
            Assert.Equal(0, await CountAsync(connection, tenant.Value, false, $"SELECT count(*) FROM public.\"{table}\""));
            Assert.Equal(0, await ExecuteAsync(connection, tenant.Value, false, $"DELETE FROM public.\"{table}\""));
        }
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await DeniedAsync(connection, tenant.Value, false, "INSERT INTO backup_transfer_leases (\"LockId\", \"OwnerId\", \"ExpiresAt\") VALUES (4712, gen_random_uuid(), now())")).SqlState);

        Assert.True(await CountAsync(connection, null, true, "SELECT count(*) FROM public.\"backup_transfer_leases\"") > 0);
        Assert.Equal(1, await ExecuteAsync(connection, null, true, "UPDATE backup_transfer_leases SET \"ExpiresAt\" = \"ExpiresAt\" WHERE \"LockId\" = 4711"));

        foreach (var statement in TenantPolicyConvention.DisableStatements("backup_transfer_leases")) await fixture.ExecuteAsync(statement);
        try
        {
            Assert.True(await CountAsync(connection, tenant.Value, false, "SELECT count(*) FROM public.\"backup_transfer_leases\"") > 0);
        }
        finally
        {
            foreach (var statement in TenantPolicyConvention.EnableStatements("backup_transfer_leases")) await fixture.ExecuteAsync(statement);
        }
    }

    [Fact]
    public async Task GlobalCapacityCounterIsPlatformOnly()
    {
        await fixture.ExecuteAsync("""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', 0, now())
            ON CONFLICT DO NOTHING
            """);
        var tenant = TenantId.New();
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal(0, await ExecuteAsync(connection, tenant.Value, false, "UPDATE backup_capacity_counters SET \"Held\" = \"Held\" WHERE \"Scope\" = 'global'"));
        Assert.Equal(0, await ExecuteAsync(connection, tenant.Value, false, "DELETE FROM backup_capacity_counters WHERE \"Scope\" = 'global'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await DeniedAsync(connection, tenant.Value, false, """
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', '00000000-0000-0000-0000-000000000000', '00000000-0000-0000-0000-000000000000', 1, now())
            ON CONFLICT DO NOTHING
            """)).SqlState);
        Assert.Equal(1, await ExecuteAsync(connection, null, true, "UPDATE backup_capacity_counters SET \"Held\" = \"Held\" WHERE \"Scope\" = 'global'"));
    }

    [Fact]
    public async Task TenantQueriesKeepTheirTenantIndexes()
    {
        var a = await _kit.AddAgentAsync();
        var b = await _kit.AddAgentAsync();
        var job = await _kit.AddJobAsync(a);
        var store = _kit.Store(Limits(agent: 1000));
        for (var index = 0; index < 100; index++)
            await _kit.StartRunAsync(store, job, $"plan-{index}", T0.AddMinutes(index));
        await fixture.ExecuteAsync($"""
            INSERT INTO agent_logs ("Id", "TenantId", "AgentId", "Timestamp", "Code", "Message", "Level")
            SELECT gen_random_uuid(), seed.tenant, seed.agent, now() - (entry || ' seconds')::interval, 'agent.heartbeat', 'plan', 'Information'
            FROM generate_series(1, 2000) entry
            CROSS JOIN (VALUES ('{a.TenantId.Value}'::uuid, '{a.AgentId.Value}'::uuid), ('{b.TenantId.Value}'::uuid, '{b.AgentId.Value}'::uuid)) seed(tenant, agent);
            """);

        await using var connection = await OpenRuntimeAsync();
        var runPlan = await ExplainAsync(connection, a.TenantId.Value,
            $"SELECT \"Id\" FROM backup_runs WHERE \"TenantId\" = '{a.TenantId.Value}' ORDER BY \"CreatedAt\" DESC LIMIT 20");
        var logPlan = await ExplainAsync(connection, a.TenantId.Value,
            $"SELECT \"Id\" FROM agent_logs WHERE \"TenantId\" = '{a.TenantId.Value}' ORDER BY \"Timestamp\" DESC LIMIT 50");

        Assert.Contains("IX_backup_runs_TenantId_CreatedAt", runPlan, StringComparison.Ordinal);
        Assert.Contains("IX_agent_logs_tenant_time", logPlan, StringComparison.Ordinal);
    }

    private static async Task<string> ExplainAsync(NpgsqlConnection connection, Guid tenant, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, false);
            await using var command = new NpgsqlCommand("EXPLAIN (COSTS OFF) " + sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync();
            var lines = new List<string>();
            while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
            return string.Join("\n", lines);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private async Task<(StoreAgent A, StoreAgent B)> SeedWorkflowTenantsAsync()
    {
        var a = await _kit.AddAgentAsync();
        var b = await _kit.AddAgentAsync();
        var store = _kit.Store(Limits(agent: 4));
        foreach (var agent in new[] { a, b })
        {
            var job = await _kit.AddJobAsync(agent);
            await _kit.StartRunAsync(store, job, $"rls-{agent.TenantId.Value:N}", T0);
            var claim = (await ClaimAsync(store, agent, T0))!;
            await StartAttemptAsync(store, claim, T0.AddSeconds(1));
            await CompleteAsync(store, claim, Success(T0), T0.AddSeconds(2));
        }
        await using var database = fixture.CreatePlatformContext();
        foreach (var agent in new[] { a, b })
        {
            var artifact = await database.BackupArtifacts.Include(row => row.Replicas).SingleAsync(row => row.TenantId == agent.TenantId);
            var replica = Assert.Single(artifact.Replicas);
            var restore = new RestoreOperation(Guid.NewGuid(), agent.TenantId, artifact.Id, replica.Id, RestoreSourceAccess.BackendRelayed, agent.AgentId,
                new RestoreTarget("sql-target", null, true, null, true, false), "bp_verify_" + Guid.NewGuid().ToString("N"), RestoreMode.NewDatabase, false, null,
                Guid.NewGuid().ToString("N"), "rls-fixture", null, T0, RestorePurpose.Verification);
            restore.QueueFirstAttempt(Guid.NewGuid(), T0);
            database.RestoreOperations.Add(restore);
        }
        await database.SaveChangesAsync();
        return (a, b);
    }

    private async Task SeedRawTablesAsync(StoreAgent a, StoreAgent b)
    {
        await using var database = fixture.CreatePlatformContext();
        foreach (var agent in new[] { a, b })
        {
            var attempt = await database.BackupRunAttempts.FirstAsync(row => row.TenantId == agent.TenantId);
            await fixture.ExecuteAsync($"""
                INSERT INTO agent_logs ("Id", "TenantId", "AgentId", "Timestamp", "Code", "Message", "Level")
                VALUES (gen_random_uuid(), '{agent.TenantId.Value}', '{agent.AgentId.Value}', now(), 'agent.heartbeat', 'rls', 'Information');
                INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt")
                VALUES ('{attempt.RunId}', '{agent.TenantId.Value}', 1024, now(), now() + interval '1 hour') ON CONFLICT DO NOTHING;
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "BytesWritten", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES (gen_random_uuid(), '{agent.TenantId.Value}', '{attempt.Id}', '{attempt.RunId}', 'Open', 'tmp/rls', 'final/rls', 0, now() + interval '1 hour', now(), now());
                """);
        }
    }

    private async Task AssertTableIsolationAsync(string table, string tenantColumn, Guid tenantA, Guid tenantB)
    {
        await using var connection = await OpenRuntimeAsync();

        Assert.Equal(0, await CountAsync(connection, null, false, $"SELECT count(*) FROM public.\"{table}\""));
        Assert.Equal(0, await CountAsync(connection, tenantA, false, $"SELECT count(*) FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{tenantB}'"));
        Assert.True(await CountAsync(connection, tenantA, false, $"SELECT count(*) FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{tenantA}'") > 0);
        Assert.Equal(0, await ExecuteAsync(connection, tenantA, false, $"UPDATE public.\"{table}\" SET \"{tenantColumn}\" = \"{tenantColumn}\" WHERE \"{tenantColumn}\" = '{tenantB}'"));
        Assert.Equal(0, await ExecuteAsync(connection, tenantA, false, $"DELETE FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{tenantB}'"));

        var move = await DeniedAsync(connection, tenantA, false, $"UPDATE public.\"{table}\" SET \"{tenantColumn}\" = '{tenantB}' WHERE \"{tenantColumn}\" = '{tenantA}'");
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, move.SqlState);

        await CopyForeignRowAsync(connection, table, tenantColumn, tenantB);
        var insert = await DeniedAsync(connection, tenantA, false, await ForeignCopyInsertSqlAsync(connection, table, tenantColumn));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
    }

    private async Task ProveExposureWithoutPolicyAsync(string table)
    {
        foreach (var statement in TenantPolicyConvention.DisableStatements(table)) await fixture.ExecuteAsync(statement);
        try
        {
            await using var connection = await OpenRuntimeAsync();
            Assert.True(await CountAsync(connection, null, false, $"SELECT count(*) FROM public.\"{table}\"") > 0);
        }
        finally
        {
            foreach (var statement in TenantPolicyConvention.EnableStatements(table)) await fixture.ExecuteAsync(statement);
        }
    }

    private static async Task CopyForeignRowAsync(NpgsqlConnection connection, string table, string tenantColumn, Guid foreignTenant)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, null, true);
            await using var command = new NpgsqlCommand($"CREATE TEMP TABLE rls_foreign_copy AS SELECT * FROM public.\"{table}\" WHERE \"{tenantColumn}\" = '{foreignTenant}' LIMIT 1", connection, transaction);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private static async Task<string> ForeignCopyInsertSqlAsync(NpgsqlConnection connection, string table, string tenantColumn)
    {
        var columns = new List<string>();
        var selected = new List<string>();
        await using (var command = new NpgsqlCommand("""
            SELECT attribute.attname,
                   attribute.atttypid::regtype::text,
                   EXISTS (SELECT 1 FROM pg_index index
                           WHERE index.indrelid = relation.oid AND index.indisprimary AND attribute.attnum = ANY(index.indkey))
            FROM pg_attribute attribute
            JOIN pg_class relation ON relation.oid = attribute.attrelid
            JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = 'public' AND relation.relname = @table
              AND attribute.attnum > 0 AND NOT attribute.attisdropped
            ORDER BY attribute.attnum
            """, connection))
        {
            command.Parameters.AddWithValue("table", table);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(0);
                var type = reader.GetString(1);
                var primaryKey = reader.GetBoolean(2);
                columns.Add($"\"{name}\"");
                selected.Add(primaryKey && name != tenantColumn && type == "uuid" ? "gen_random_uuid()" : $"\"{name}\"");
            }
        }
        return $"INSERT INTO public.\"{table}\" ({string.Join(", ", columns)}) SELECT {string.Join(", ", selected)} FROM rls_foreign_copy";
    }

    private async Task<NpgsqlConnection> OpenRuntimeAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task SetScopeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid? tenant, bool platform)
    {
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true), set_config('app.platform_operation', @platform, true)", connection, transaction);
        command.Parameters.AddWithValue("tenant", tenant?.ToString("D") ?? string.Empty);
        command.Parameters.AddWithValue("platform", platform ? "on" : string.Empty);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
    {
        if (tenant is null && !platform)
        {
            await using var plain = new NpgsqlCommand(sql, connection);
            return (long)(await plain.ExecuteScalarAsync())!;
        }
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await SetScopeAsync(connection, transaction, tenant, platform);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            return (long)(await command.ExecuteScalarAsync())!;
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, Guid? tenant, bool platform, string sql)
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
