using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DropArtifactRetentionDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DatabaseSessionSettings.MigrationPlatformScopeSql);

            migrationBuilder.DropIndex(
                name: "ix_backup_artifacts_retention_due",
                table: "backup_artifacts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_artifact_retention",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "RetentionAppliedAt",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "RetentionExpiresAt",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "Sealed",
                table: "backup_artifacts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_artifact_retention",
                table: "backup_artifacts",
                sql: "\"RetentionGracePeriod\" BETWEEN interval '1 second' AND interval '365 days'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DatabaseSessionSettings.MigrationPlatformScopeSql);

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_artifact_retention",
                table: "backup_artifacts");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RetentionAppliedAt",
                table: "backup_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RetentionExpiresAt",
                table: "backup_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Sealed",
                table: "backup_artifacts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_backup_artifacts_retention_due",
                table: "backup_artifacts",
                column: "RetentionExpiresAt",
                filter: "\"RetentionExpiresAt\" IS NOT NULL AND \"RetentionPinnedAt\" IS NULL AND \"RetentionAppliedAt\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_artifact_retention",
                table: "backup_artifacts",
                sql: "\"RetentionGracePeriod\" BETWEEN interval '1 second' AND interval '365 days' AND (\"RetentionExpiresAt\" IS NULL OR (\"AcceptedAt\" IS NOT NULL AND \"RetentionExpiresAt\" > \"AcceptedAt\"))");
        }
    }
}
