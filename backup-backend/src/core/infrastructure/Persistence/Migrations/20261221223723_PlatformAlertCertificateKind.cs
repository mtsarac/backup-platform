using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAlertCertificateKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "platform_alert_conditions",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions",
                sql: "\"Kind\" IN ('AreaCapacity','SilentAgents','CertificateExpiry')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "platform_alert_conditions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(24)",
                oldMaxLength: 24);

            migrationBuilder.AddCheckConstraint(
                name: "ck_platform_alert_conditions_kind",
                table: "platform_alert_conditions",
                sql: "\"Kind\" IN ('AreaCapacity','SilentAgents')");
        }
    }
}
