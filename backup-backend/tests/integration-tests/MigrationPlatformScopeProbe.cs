using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.IntegrationTests;

[Migration("20261226070000_MigrationPlatformScopeProbe")]
[DbContext(typeof(PlatformDbContext))]
public sealed class MigrationPlatformScopeProbe : Migration
{
    internal const string Sql = """
        DO $probe$
        DECLARE
            changed integer;
            accepted boolean := false;
        BEGIN
            UPDATE public.tenants SET "BackupDeletionPaused" = true
            WHERE "Id" IN ('10000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000002');
            GET DIAGNOSTICS changed = ROW_COUNT;
            IF changed <> 2 THEN
                RAISE EXCEPTION 'MIGRATION_PROBE|platform_operation=%|updated=%', current_setting('app.platform_operation', true), changed;
            END IF;
            BEGIN
                ALTER TABLE public.notification_events ADD CONSTRAINT ck_migration_probe_orphan
                    FOREIGN KEY ("SubjectId") REFERENCES public.users ("Id");
                accepted := true;
            EXCEPTION WHEN foreign_key_violation THEN
                NULL;
            END;
            IF accepted THEN
                RAISE EXCEPTION 'MIGRATION_PROBE|orphan_foreign_key_was_accepted';
            END IF;
        END $probe$;
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Sql);
}

[Migration("20261226070001_MigrationPlatformScopeSuppressTransactionProbe")]
[DbContext(typeof(PlatformDbContext))]
public sealed class MigrationPlatformScopeSuppressTransactionProbe : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(MigrationPlatformScopeProbe.Sql, suppressTransaction: true);
}
