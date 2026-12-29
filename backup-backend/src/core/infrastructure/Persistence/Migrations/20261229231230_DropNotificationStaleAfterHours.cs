using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DropNotificationStaleAfterHours : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notification_policies_thresholds",
                table: "notification_policies");

            migrationBuilder.DropColumn(
                name: "StaleAfterHours",
                table: "notification_policies");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notification_policies_thresholds",
                table: "notification_policies",
                sql: "\"AgentOfflineAfterMinutes\" BETWEEN 5 AND 1440 AND \"ReminderIntervalHours\" BETWEEN 0 AND 168 AND \"MaxNotificationsPerHour\" BETWEEN 1 AND 200");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notification_policies_thresholds",
                table: "notification_policies");

            migrationBuilder.AddColumn<int>(
                name: "StaleAfterHours",
                table: "notification_policies",
                type: "integer",
                nullable: false,
                defaultValue: 48);

            migrationBuilder.AddCheckConstraint(
                name: "ck_notification_policies_thresholds",
                table: "notification_policies",
                sql: "\"StaleAfterHours\" BETWEEN 1 AND 720 AND \"AgentOfflineAfterMinutes\" BETWEEN 5 AND 1440 AND \"ReminderIntervalHours\" BETWEEN 0 AND 168 AND \"MaxNotificationsPerHour\" BETWEEN 1 AND 200");
        }
    }
}
