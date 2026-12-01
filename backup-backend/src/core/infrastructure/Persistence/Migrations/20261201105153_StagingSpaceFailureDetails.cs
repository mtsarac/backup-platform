using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    public partial class StagingSpaceFailureDetails : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "StagingAvailableBytes",
                table: "backup_run_attempts",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "StagingNeededBytes",
                table: "backup_run_attempts",
                type: "bigint",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StagingAvailableBytes",
                table: "backup_run_attempts");

            migrationBuilder.DropColumn(
                name: "StagingNeededBytes",
                table: "backup_run_attempts");
        }
    }
}
