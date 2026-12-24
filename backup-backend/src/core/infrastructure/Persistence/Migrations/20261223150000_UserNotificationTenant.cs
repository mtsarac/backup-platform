using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UserNotificationTenant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE public."user_notifications" ADD COLUMN IF NOT EXISTS "RecognizedAt" timestamp with time zone;
                """);

            foreach (var table in new[] { "notification_events", "user_notifications" })
            {
                foreach (var statement in TenantPolicyConvention.DisableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }

            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    expected bigint;
                    changed bigint;
                BEGIN
                    SELECT count(*) INTO expected FROM public."user_notifications" AS user_notification
                    WHERE user_notification."TenantId" IS NULL
                      AND EXISTS (SELECT 1 FROM public."notification_events" AS notification_event
                                  WHERE notification_event."Id" = user_notification."EventId" AND notification_event."TenantId" IS NOT NULL);
                    UPDATE public."user_notifications" AS user_notification SET "TenantId" = notification_event."TenantId"
                    FROM public."notification_events" AS notification_event
                    WHERE user_notification."EventId" = notification_event."Id"
                      AND notification_event."TenantId" IS NOT NULL AND user_notification."TenantId" IS NULL;
                    GET DIAGNOSTICS changed = ROW_COUNT;
                    IF changed <> expected THEN
                        RAISE EXCEPTION 'The user notification tenant backfill changed % rows, expected %', changed, expected;
                    END IF;
                END $$;
                ALTER TABLE public."user_notifications" ADD CONSTRAINT fk_user_notification_event_tenant
                    FOREIGN KEY ("EventId", "TenantId") REFERENCES public."notification_events" ("Id", "TenantId") ON DELETE CASCADE;
                """);

            foreach (var table in new[] { "notification_events", "user_notifications" })
            {
                foreach (var statement in TenantPolicyConvention.EnableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }

            migrationBuilder.Sql("""
                REVOKE UPDATE ON TABLE public."user_notifications" FROM backup_platform_runtime;
                GRANT UPDATE ("ReadAt", "EmailHandledAt", "RecognizedAt") ON TABLE public."user_notifications" TO backup_platform_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
