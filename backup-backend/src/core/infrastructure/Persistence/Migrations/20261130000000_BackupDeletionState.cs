using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261130000000_BackupDeletionState")]
public sealed class BackupDeletionState : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(name: "BackupDeletionStartsAt", table: "tenants", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>(name: "BackupDeletionDeadline", table: "tenants", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "BackupDeletionPaused", table: "tenants", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.Sql("""
            UPDATE tenants t SET "BackupDeletionStartsAt" = current_subscription."EndsAt",
                                 "BackupDeletionDeadline" = current_subscription."EndsAt" + interval '90 days'
            FROM (
                SELECT DISTINCT ON ("TenantId") "TenantId", "EndsAt", "Status"
                FROM tenant_subscriptions
                ORDER BY "TenantId", CASE WHEN "Status" IN (1, 2) THEN 0 ELSE 1 END, "CreatedAt" DESC, "Id" DESC
            ) AS current_subscription
            WHERE t."Id" = current_subscription."TenantId" AND current_subscription."Status" <> 4
              AND current_subscription."EndsAt" IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "BackupDeletionStartsAt", table: "tenants");
        migrationBuilder.DropColumn(name: "BackupDeletionDeadline", table: "tenants");
        migrationBuilder.DropColumn(name: "BackupDeletionPaused", table: "tenants");
    }
}
