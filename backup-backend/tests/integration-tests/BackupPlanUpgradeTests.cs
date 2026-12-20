using BackupPlatform.Application.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class BackupPlanUpgradeTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task UpgradeResetsThePlanCancelsInterruptedWorkAndMatchesAFreshInstall()
    {
        Assert.NotNull(fixture.ConnectionString);
        var administrative = new NpgsqlConnectionStringBuilder(PostgreSqlFixture.GetAdministrativeConnectionString());
        var upgradedName = $"bp_upgrade_{Guid.NewGuid():N}";
        var freshName = $"bp_fresh_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(administrative.ConnectionString);
        await connection.OpenAsync();
        foreach (var name in new[] { upgradedName, freshName })
        {
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\" OWNER \"{PostgreSqlFixture.OwnerRole}\"", connection) { CommandTimeout = PostgreSqlFixture.DatabaseDdlTimeoutSeconds };
            await create.ExecuteNonQueryAsync();
        }
        var upgradedConnection = OwnerConnection(administrative, upgradedName);
        var freshConnection = OwnerConnection(administrative, freshName);
        var upgraded = Options(upgradedConnection);
        var fresh = Options(freshConnection);
        try
        {
            await using (var context = new PlatformDbContext(upgraded, new MutableTenantContext(null)))
                await context.Database.MigrateAsync("20261219135415_StorageAreas");
            await SeedAsync(new NpgsqlConnectionStringBuilder(administrative.ConnectionString) { Database = upgradedName }.ConnectionString);
            await using (var context = new PlatformDbContext(upgraded, new MutableTenantContext(null)))
                await context.Database.MigrateAsync();
            await using (var context = new PlatformDbContext(fresh, new MutableTenantContext(null)))
                await context.Database.MigrateAsync();

            await AssertUpgradedAsync(upgradedConnection);
            Assert.Equal(await SchemaAsync(freshConnection), await SchemaAsync(upgradedConnection));
        }
        finally
        {
            foreach (var name in new[] { upgradedName, freshName })
            {
                await using var drop = new NpgsqlCommand($"DROP DATABASE \"{name}\" WITH (FORCE)", connection) { CommandTimeout = PostgreSqlFixture.DatabaseDdlTimeoutSeconds };
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static string OwnerConnection(NpgsqlConnectionStringBuilder administrative, string database) =>
        new NpgsqlConnectionStringBuilder(administrative.ConnectionString)
        {
            Database = database, Username = PostgreSqlFixture.OwnerRole, Password = PostgreSqlFixture.OwnerPassword
        }.ConnectionString;

    private static DbContextOptions<PlatformDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connectionString).Options;

    private static async Task SeedAsync(string connectionString)
    {
        var tenant = Guid.NewGuid();
        var agent = Guid.NewGuid();
        var job = Guid.NewGuid();
        var run = Guid.NewGuid();
        var restore = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""
            INSERT INTO tenants ("Id", "Name", "BackupDeletionPaused") VALUES ('{tenant}', 'Upgrade tenant', false);
            INSERT INTO agents ("Id", "TenantId", "HostName", "Software", "Status", "CredentialGeneration")
                VALUES ('{agent}', '{tenant}', 'upgrade-host', 'null'::jsonb, 4, 0);
            INSERT INTO backup_jobs ("Id", "TenantId", "AgentId", "Name", "BackupType", "Configuration", "CreatedAt", "Enabled", "OverlapPolicy",
                "RetentionDeleteGrace", "RetentionEnabled", "RetentionKeepFor", "RetryBackoff", "RetryInitialDelay", "RetryJitter", "RetryMaxAttempts", "RetryMaxDelay",
                "ScheduleCron", "ScheduleEffectiveFrom", "ScheduleEnabled", "ScheduleMissedRunGrace", "ScheduleTimeZone")
                VALUES ('{job}', '{tenant}', '{agent}', 'Upgrade job', 'Full', 'null'::jsonb, now(), true, 'Skip',
                interval '1 day', true, interval '30 days', 2, interval '30 seconds', 0.2, 3, interval '10 minutes',
                '0 3 * * *', now(), true, interval '30 minutes', 'UTC');
            INSERT INTO backup_runs ("Id", "TenantId", "JobId", "AgentId", "Configuration", "OverlapPolicy", "IdempotencyKey", "Status", "CurrentAttemptNumber",
                "RetryState", "BackupType", "TriggerType", "CreatedAt", "RetentionDeleteGrace", "RetentionEnabled", "RetentionKeepFor", "RetryBackoff", "RetryInitialDelay",
                "RetryJitter", "RetryMaxAttempts", "RetryMaxDelay")
                VALUES ('{run}', '{tenant}', '{job}', '{agent}', 'null'::jsonb, 'Skip', 'upgrade-run', 3, 1,
                0, 'Full', 'Manual', now(), interval '1 day', true, interval '30 days', 2, interval '30 seconds', 0.2, 3, interval '10 minutes');

            SET session_replication_role = replica;
            INSERT INTO restore_operations ("Id", "TenantId", "ArtifactId", "ReplicaId", "SourceAccess", "AgentId", "DatabaseName", "Mode", "OverwritePolicy",
                "IdempotencyKey", "RequestFingerprint", "Status", "CurrentAttemptNumber", "CreatedAt", "CleanupAttempts", "CleanupKind", "CleanupState",
                "OptionTerminateActiveConnections", "OptionVerifyBackup", "OptionVerifyChecksum", "TargetEncrypt", "TargetHost", "TargetIntegratedSecurity", "TargetTrustServerCertificate")
                VALUES ('{restore}', '{tenant}', '{Guid.NewGuid()}', '{Guid.NewGuid()}', 'AgentLocal', '{agent}', 'UpgradeDb', 'NewDatabase', 'Forbidden',
                'upgrade-restore', 'upgrade-fingerprint', 'Running', 1, now(), 0, 'None', 'Idle',
                false, false, false, true, 'sql-server', true, false);
            SET session_replication_role = origin;
            """, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertUpgradedAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT
                (SELECT count(*) FROM backup_plan_entries),
                (SELECT count(*) FROM backup_plan_entries WHERE "BackupType" = 'Full' AND NOT "ScheduleEnabled"),
                (SELECT "Status" FROM backup_runs LIMIT 1),
                (SELECT "TerminalReason" FROM backup_runs LIMIT 1),
                (SELECT "CancellationRequestedAt" IS NOT NULL FROM backup_runs LIMIT 1),
                (SELECT "Status" FROM restore_operations LIMIT 1),
                (SELECT "TargetState" FROM restore_operations LIMIT 1),
                (SELECT "FailureCode" FROM restore_operations LIMIT 1),
                (SELECT "CompletedAt" IS NOT NULL FROM restore_operations LIMIT 1),
                (SELECT count(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'backup_jobs' AND column_name IN ('BackupType', 'ScheduleCron', 'ScheduleEnabled'))
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal(6, reader.GetInt32(2));
        Assert.Equal("upgrade_reset", reader.GetString(3));
        Assert.True(reader.GetBoolean(4));
        Assert.Equal("Cancelled", reader.GetString(5));
        Assert.Equal("Unknown", reader.GetString(6));
        Assert.Equal("upgrade_reset", reader.GetString(7));
        Assert.True(reader.GetBoolean(8));
        Assert.Equal(0L, reader.GetInt64(9));
    }

    private static async Task<string> SchemaAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT string_agg(line, E'\n' ORDER BY line) FROM (
                SELECT table_name || '.' || column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, '') AS line
                FROM information_schema.columns WHERE table_schema = 'public'
                UNION ALL
                SELECT conrelid::regclass::text || ':' || conname || ':' || pg_get_constraintdef(oid)
                FROM pg_constraint WHERE connamespace = 'public'::regnamespace
                UNION ALL
                SELECT schemaname || '.' || tablename || ':' || indexname || ':' || indexdef
                FROM pg_indexes WHERE schemaname = 'public'
            ) lines
            """, connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
