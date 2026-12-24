using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAlertWebhookTransport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_platform_alert_deliveries_transport",
                table: "platform_alert_deliveries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notification_transport_settings_key",
                table: "notification_transport_settings");

            migrationBuilder.AddColumn<int>(
                name: "LastNotifiedCount",
                table: "platform_alert_conditions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_platform_alert_deliveries_transport",
                table: "platform_alert_deliveries",
                sql: "\"Transport\" IN ('email','webhook')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notification_transport_settings_key",
                table: "notification_transport_settings",
                sql: "\"Key\" IN ('email','sms','webhook')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_platform_alert_deliveries_transport",
                table: "platform_alert_deliveries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_notification_transport_settings_key",
                table: "notification_transport_settings");

            migrationBuilder.DropColumn(
                name: "LastNotifiedCount",
                table: "platform_alert_conditions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_platform_alert_deliveries_transport",
                table: "platform_alert_deliveries",
                sql: "\"Transport\" IN ('email')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notification_transport_settings_key",
                table: "notification_transport_settings",
                sql: "\"Key\" IN ('email','sms')");
        }
    }
}
