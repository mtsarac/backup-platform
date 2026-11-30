using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

/// <summary>
/// A subscription that ended before backup deletion was first deployed must not have its deadline in the past, or the first worker pass would queue its
/// backups. Such tenants get the full 90 days counted from this deployment; a deadline already further away (a subscription still running) is kept.
/// </summary>
[DbContext(typeof(PlatformDbContext))]
[Migration("20261130020000_BackupDeletionDeadlineFromDeployment")]
public sealed class BackupDeletionDeadlineFromDeployment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            UPDATE tenants SET "BackupDeletionDeadline" = now() + interval '90 days'
            WHERE "BackupDeletionDeadline" IS NOT NULL AND "BackupDeletionDeadline" < now() + interval '90 days';
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
