using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    public partial class AddDownloadSessionIsSelection : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSelection",
                table: "download_sessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SelectedPathsJson",
                table: "download_sessions",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SelectedPathsSalt",
                table: "download_sessions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSelection",
                table: "download_sessions");

            migrationBuilder.DropColumn(
                name: "SelectedPathsJson",
                table: "download_sessions");

            migrationBuilder.DropColumn(
                name: "SelectedPathsSalt",
                table: "download_sessions");
        }
    }
}
