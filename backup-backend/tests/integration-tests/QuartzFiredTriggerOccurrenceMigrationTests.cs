using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.IntegrationTests;

public sealed class QuartzFiredTriggerOccurrenceMigrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task UpgradeAddsTheOccurrenceAndRetryAttemptColumnsAndKeepsFiredTriggers()
    {
        await using var context = fixture.CreateMigrationContext();
        var migrator = context.GetService<IMigrator>();
        await context.Database.ExecuteSqlRawAsync("""
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211000000_QuartzFiredTriggerOccurrence';
            ALTER TABLE quartz.qrtz_fired_triggers DROP COLUMN occurrence_time;
            ALTER TABLE quartz.qrtz_fired_triggers DROP COLUMN retry_attempt;
            INSERT INTO quartz.qrtz_fired_triggers (sched_name, entry_id, trigger_name, trigger_group, instance_name, fired_time, sched_time, priority, state, is_nonconcurrent)
            VALUES ('test', 'entry', 'trigger', 'group', 'node', 1, 2, 5, 'WAITING', false);
            """);
        await migrator.MigrateAsync();
        Assert.Equal(2L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM information_schema.columns WHERE table_schema = 'quartz' AND table_name = 'qrtz_fired_triggers' AND column_name IN ('occurrence_time', 'retry_attempt')").SingleAsync());
        Assert.Equal(1L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM quartz.qrtz_fired_triggers WHERE sched_name = 'test' AND occurrence_time IS NULL AND retry_attempt IS NULL").SingleAsync());
    }
}
