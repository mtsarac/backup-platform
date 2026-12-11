using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261211000000_QuartzFiredTriggerOccurrence")]
public sealed class QuartzFiredTriggerOccurrence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE quartz.qrtz_fired_triggers ADD COLUMN IF NOT EXISTS occurrence_time bigint NULL;
            ALTER TABLE quartz.qrtz_fired_triggers ADD COLUMN IF NOT EXISTS retry_attempt integer NULL;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM quartz.qrtz_fired_triggers WHERE occurrence_time IS NOT NULL OR retry_attempt IS NOT NULL) THEN
                    RAISE EXCEPTION 'Cannot remove Quartz fired trigger occurrence columns while they contain data';
                END IF;
                ALTER TABLE quartz.qrtz_fired_triggers DROP COLUMN occurrence_time;
                ALTER TABLE quartz.qrtz_fired_triggers DROP COLUMN retry_attempt;
            END $$;
            """);
}
