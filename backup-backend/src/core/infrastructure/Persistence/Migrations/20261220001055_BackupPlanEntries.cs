using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackupPlanEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_backup_jobs_scheduled",
                table: "backup_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_jobs_schedule",
                table: "backup_jobs");

            migrationBuilder.DropColumn(
                name: "BackupType",
                table: "backup_jobs");

            migrationBuilder.DropColumn(
                name: "ScheduleCron",
                table: "backup_jobs");

            migrationBuilder.DropColumn(
                name: "ScheduleEffectiveFrom",
                table: "backup_jobs");

            migrationBuilder.DropColumn(
                name: "ScheduleEnabled",
                table: "backup_jobs");

            migrationBuilder.DropColumn(
                name: "ScheduleMissedRunGrace",
                table: "backup_jobs");

            migrationBuilder.DropColumn(
                name: "ScheduleTimeZone",
                table: "backup_jobs");

            migrationBuilder.CreateTable(
                name: "backup_plan_entries",
                columns: table => new
                {
                    BackupType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduleEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    ScheduleCron = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ScheduleTimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScheduleMissedRunGrace = table.Column<TimeSpan>(type: "interval", nullable: false),
                    ScheduleEffectiveFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_plan_entries", x => new { x.JobId, x.BackupType });
                    table.ForeignKey(
                        name: "FK_backup_plan_entries_backup_jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "backup_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs",
                sql: "\"OverlapPolicy\" IN ('Skip','Queue')");

            migrationBuilder.Sql("""
                INSERT INTO backup_plan_entries ("JobId", "BackupType", "ScheduleEnabled", "ScheduleCron", "ScheduleTimeZone", "ScheduleMissedRunGrace", "ScheduleEffectiveFrom")
                SELECT "Id", 'Full', false, '0 2 * * *', 'UTC', interval '30 minutes', now() FROM backup_jobs;

                UPDATE backup_run_attempts a
                SET "Status" = 6, "CompletedAt" = now(), "TerminalReason" = 'upgrade_reset', "LeaseToken" = NULL, "LeaseExpiresAt" = NULL
                FROM backup_runs r
                WHERE a."RunId" = r."Id" AND a."TenantId" = r."TenantId" AND a."Status" IN (1, 2, 3, 9) AND r."Status" IN (1, 2, 3, 8, 9);

                UPDATE backup_runs
                SET "Status" = 6, "CompletedAt" = now(), "CancellationRequestedAt" = now(), "TerminalReason" = 'upgrade_reset', "RetryState" = 0, "NextAttemptAt" = NULL
                WHERE "Status" IN (1, 2, 3, 8, 9);

                UPDATE restore_attempts a
                SET "Status" = 'Cancelled', "CompletedAt" = now(), "TargetState" = 'Unknown', "FailureCode" = 'upgrade_reset', "LeaseToken" = NULL, "LeaseExpiresAt" = NULL
                FROM restore_operations o
                WHERE a."OperationId" = o."Id" AND a."TenantId" = o."TenantId" AND a."Status" IN ('Pending', 'Leased', 'Running') AND o."Status" IN ('Pending', 'Leased', 'Running');

                DELETE FROM restore_replica_pins p
                USING restore_operations o
                WHERE p."OperationId" = o."Id" AND p."TenantId" = o."TenantId" AND o."Status" IN ('Pending', 'Leased', 'Running');

                UPDATE restore_operations
                SET "Status" = 'Cancelled', "CompletedAt" = now(), "TargetState" = 'Unknown', "FailureCode" = 'upgrade_reset'
                WHERE "Status" IN ('Pending', 'Leased', 'Running');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backup_plan_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs");

            migrationBuilder.AddColumn<string>(
                name: "BackupType",
                table: "backup_jobs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ScheduleCron",
                table: "backup_jobs",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ScheduleEffectiveFrom",
                table: "backup_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ScheduleEnabled",
                table: "backup_jobs",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "ScheduleMissedRunGrace",
                table: "backup_jobs",
                type: "interval",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduleTimeZone",
                table: "backup_jobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_backup_jobs_scheduled",
                table: "backup_jobs",
                columns: new[] { "TenantId", "Id" },
                filter: "\"Enabled\" AND \"ScheduleEnabled\"");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs",
                sql: "\"BackupType\" IN ('Full','Differential','TransactionLog') AND \"OverlapPolicy\" IN ('Skip','Queue')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_jobs_schedule",
                table: "backup_jobs",
                sql: "(\"ScheduleEnabled\" IS NULL AND \"ScheduleCron\" IS NULL AND \"ScheduleTimeZone\" IS NULL AND \"ScheduleMissedRunGrace\" IS NULL AND \"ScheduleEffectiveFrom\" IS NULL) OR (\"ScheduleEnabled\" IS NOT NULL AND \"ScheduleCron\" IS NOT NULL AND \"ScheduleTimeZone\" IS NOT NULL AND \"ScheduleMissedRunGrace\" IS NOT NULL AND \"ScheduleEffectiveFrom\" IS NOT NULL AND \"ScheduleMissedRunGrace\" BETWEEN interval '1 minute' AND interval '7 days')");
        }
    }
}
