using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FailedRunDigest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "platform_failed_run_digest_entries",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    TerminalStatus = table.Column<int>(type: "integer", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DigestKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_failed_run_digest_entries", x => new { x.RunId, x.TerminalStatus });
                });

            migrationBuilder.CreateTable(
                name: "platform_failed_run_digest_state",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    WatermarkAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastDigestAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_failed_run_digest_state", x => x.Id);
                    table.CheckConstraint("ck_platform_failed_run_digest_state_singleton", "\"Id\" = 1");
                });

            migrationBuilder.CreateIndex(
                name: "ix_backup_runs_failed_completed",
                table: "backup_runs",
                columns: new[] { "CompletedAt", "Id" },
                filter: "\"Status\" IN (5, 7)");

            migrationBuilder.CreateIndex(
                name: "ix_platform_failed_run_digest_entries_completed",
                table: "platform_failed_run_digest_entries",
                column: "CompletedAt");

            migrationBuilder.CreateIndex(
                name: "ix_platform_failed_run_digest_entries_digest",
                table: "platform_failed_run_digest_entries",
                column: "DigestKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "platform_failed_run_digest_entries");

            migrationBuilder.DropTable(
                name: "platform_failed_run_digest_state");

            migrationBuilder.DropIndex(
                name: "ix_backup_runs_failed_completed",
                table: "backup_runs");
        }
    }
}
