using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TypedScheduleOccurrences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_backup_schedule_occurrences_TenantId_JobId_ScheduledAt",
                table: "backup_schedule_occurrences");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_occurrence_outcome",
                table: "backup_schedule_occurrences");

            migrationBuilder.DropIndex(
                name: "IX_backup_runs_TenantId_JobId_ScheduledOccurrence",
                table: "backup_runs");

            migrationBuilder.AddColumn<string>(
                name: "BackupType",
                table: "backup_schedule_occurrences",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");
            migrationBuilder.Sql("UPDATE backup_schedule_occurrences SET \"BackupType\" = 'Full' WHERE \"BackupType\" = '';");
            migrationBuilder.Sql("ALTER TABLE backup_schedule_occurrences ALTER COLUMN \"BackupType\" DROP DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "IX_backup_schedule_occurrences_TenantId_JobId_BackupType_Sched~",
                table: "backup_schedule_occurrences",
                columns: new[] { "TenantId", "JobId", "BackupType", "ScheduledAt" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_occurrence_outcome",
                table: "backup_schedule_occurrences",
                sql: "\"Outcome\" IN ('RunCreated','SkippedOverlap','MissedGraceExpired','MissedSuperseded','JobDisabled','AdmissionDenied','SkippedNoChain')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_occurrence_type",
                table: "backup_schedule_occurrences",
                sql: "\"BackupType\" IN ('Full','Differential','TransactionLog')");

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_TenantId_JobId_BackupType_ScheduledOccurrence",
                table: "backup_runs",
                columns: new[] { "TenantId", "JobId", "BackupType", "ScheduledOccurrence" },
                unique: true,
                filter: "\"ScheduledOccurrence\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_backup_schedule_occurrences_TenantId_JobId_BackupType_Sched~",
                table: "backup_schedule_occurrences");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_occurrence_outcome",
                table: "backup_schedule_occurrences");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_occurrence_type",
                table: "backup_schedule_occurrences");

            migrationBuilder.DropIndex(
                name: "IX_backup_runs_TenantId_JobId_BackupType_ScheduledOccurrence",
                table: "backup_runs");

            migrationBuilder.DropColumn(
                name: "BackupType",
                table: "backup_schedule_occurrences");

            migrationBuilder.CreateIndex(
                name: "IX_backup_schedule_occurrences_TenantId_JobId_ScheduledAt",
                table: "backup_schedule_occurrences",
                columns: new[] { "TenantId", "JobId", "ScheduledAt" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_occurrence_outcome",
                table: "backup_schedule_occurrences",
                sql: "\"Outcome\" IN ('RunCreated','SkippedOverlap','MissedGraceExpired','MissedSuperseded','JobDisabled','AdmissionDenied')");

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_TenantId_JobId_ScheduledOccurrence",
                table: "backup_runs",
                columns: new[] { "TenantId", "JobId", "ScheduledOccurrence" },
                unique: true,
                filter: "\"ScheduledOccurrence\" IS NOT NULL");
        }
    }
}
