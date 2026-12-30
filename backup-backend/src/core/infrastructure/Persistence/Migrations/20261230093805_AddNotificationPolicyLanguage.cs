using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationPolicyLanguage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "notification_policies",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Turkish");

            migrationBuilder.AddCheckConstraint(
                name: "ck_notification_policies_language",
                table: "notification_policies",
                sql: "\"Language\" IN ('Turkish','English')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_notification_policies_language",
                table: "notification_policies");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "notification_policies");
        }
    }
}
