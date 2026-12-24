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
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    TerminalReason = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_failed_run_digest_entries", x => new { x.RunId, x.TerminalStatus, x.AttemptNumber });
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
                name: "ix_backup_lifecycle_facts_failed_at",
                table: "backup_lifecycle_facts",
                column: "At",
                filter: "\"Kind\" = 'BackupRunFailed'");

            migrationBuilder.CreateIndex(
                name: "ix_platform_failed_run_digest_entries_completed",
                table: "platform_failed_run_digest_entries",
                column: "CompletedAt");

            foreach (var statement in TenantPolicyConvention.EnableStatements("platform_failed_run_digest_entries"))
            {
                migrationBuilder.Sql(statement);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in TenantPolicyConvention.DisableStatements("platform_failed_run_digest_entries"))
            {
                migrationBuilder.Sql(statement);
            }

            migrationBuilder.DropTable(
                name: "platform_failed_run_digest_entries");

            migrationBuilder.DropTable(
                name: "platform_failed_run_digest_state");

            migrationBuilder.DropIndex(
                name: "ix_backup_lifecycle_facts_failed_at",
                table: "backup_lifecycle_facts");
        }
    }
}
