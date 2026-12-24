using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAlertDeletionStoppedKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions",
                sql: "\"Kind\" IN ('AreaCapacity','SilentAgents','CertificateExpiry','DeletionStopped')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions",
                sql: "\"Kind\" IN ('AreaCapacity','SilentAgents','CertificateExpiry')");
        }
    }
}
