using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackupTypeWidening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_runs_type",
                table: "backup_runs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_artifact_type",
                table: "backup_artifacts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_runs_type",
                table: "backup_runs",
                sql: "\"BackupType\" IN ('Full','Differential','TransactionLog')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs",
                sql: "\"BackupType\" IN ('Full','Differential','TransactionLog') AND \"OverlapPolicy\" IN ('Skip','Queue')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_artifact_type",
                table: "backup_artifacts",
                sql: "\"BackupType\" IN ('Full','Differential','TransactionLog')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_runs_type",
                table: "backup_runs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_artifact_type",
                table: "backup_artifacts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_runs_type",
                table: "backup_runs",
                sql: "\"BackupType\" = 'Full'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_job_policy",
                table: "backup_jobs",
                sql: "\"BackupType\" = 'Full' AND \"OverlapPolicy\" IN ('Skip','Queue')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_artifact_type",
                table: "backup_artifacts",
                sql: "\"BackupType\" = 'Full'");
        }
    }
}
