using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackupChains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AnchorBaseLsn",
                table: "backup_artifacts",
                type: "numeric(25,0)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BackupFinishedAt",
                table: "backup_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ChainId",
                table: "backup_artifacts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DatabaseFamilyId",
                table: "backup_artifacts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DifferentialBaseLsn",
                table: "backup_artifacts",
                type: "numeric(25,0)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FirstLsn",
                table: "backup_artifacts",
                type: "numeric(25,0)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ForkPointLsn",
                table: "backup_artifacts",
                type: "numeric(25,0)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasBulkLoggedData",
                table: "backup_artifacts",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCopyOnly",
                table: "backup_artifacts",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "LastLsn",
                table: "backup_artifacts",
                type: "numeric(25,0)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastValidRestoreTime",
                table: "backup_artifacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecoveryForkId",
                table: "backup_artifacts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecoveryModel",
                table: "backup_artifacts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceDatabaseName",
                table: "backup_artifacts",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "backup_chains",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DatabaseName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    DatabaseFamilyId = table.Column<Guid>(type: "uuid", nullable: false),
                    AnchorArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                    AdmissionState = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    BrokenReason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastMemberAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_chains", x => x.Id);
                    table.UniqueConstraint("AK_backup_chains_Id_TenantId", x => new { x.Id, x.TenantId });
                    table.CheckConstraint("ck_backup_chains_closed", "(\"AdmissionState\" = 'Active' AND \"ClosedAt\" IS NULL) OR (\"AdmissionState\" <> 'Active' AND \"ClosedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_backup_chains_family", "\"DatabaseFamilyId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_backup_chains_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_backup_chains_reason", "(\"AdmissionState\" = 'Broken' AND \"BrokenReason\" IS NOT NULL) OR (\"AdmissionState\" <> 'Broken' AND \"BrokenReason\" IS NULL)");
                    table.CheckConstraint("ck_backup_chains_state", "\"AdmissionState\" IN ('Active','Closed','Broken')");
                    table.CheckConstraint("ck_backup_chains_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_backup_chains_timestamps", "\"LastMemberAt\" >= \"CreatedAt\" AND (\"ClosedAt\" IS NULL OR \"ClosedAt\" >= \"CreatedAt\")");
                    table.ForeignKey(
                        name: "FK_backup_chains_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_ChainId_TenantId",
                table: "backup_artifacts",
                columns: new[] { "ChainId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_backup_artifacts_TenantId_ChainId",
                table: "backup_artifacts",
                columns: new[] { "TenantId", "ChainId" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_backup_artifact_chain_lsn",
                table: "backup_artifacts",
                sql: "(\"FirstLsn\" IS NULL AND \"LastLsn\" IS NULL AND \"AnchorBaseLsn\" IS NULL AND \"DifferentialBaseLsn\" IS NULL AND \"ForkPointLsn\" IS NULL AND \"DatabaseFamilyId\" IS NULL AND \"RecoveryForkId\" IS NULL AND \"BackupFinishedAt\" IS NULL AND \"RecoveryModel\" IS NULL AND \"SourceDatabaseName\" IS NULL) OR (\"FirstLsn\" >= 0 AND \"LastLsn\" >= \"FirstLsn\" AND (\"AnchorBaseLsn\" IS NULL OR \"AnchorBaseLsn\" >= 0) AND (\"DifferentialBaseLsn\" IS NULL OR \"DifferentialBaseLsn\" >= 0) AND (\"ForkPointLsn\" IS NULL OR \"ForkPointLsn\" >= 0) AND \"BackupFinishedAt\" IS NOT NULL AND \"RecoveryModel\" IS NOT NULL AND \"SourceDatabaseName\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_backup_chains_newest_active",
                table: "backup_chains",
                columns: new[] { "TenantId", "JobId", "DatabaseName", "CreatedAt" },
                filter: "\"AdmissionState\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_backup_chains_TenantId",
                table: "backup_chains",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_backup_chains_TenantId_AnchorArtifactId",
                table: "backup_chains",
                columns: new[] { "TenantId", "AnchorArtifactId" });

            migrationBuilder.AddForeignKey(
                name: "FK_backup_artifacts_backup_chains_ChainId_TenantId",
                table: "backup_artifacts",
                columns: new[] { "ChainId", "TenantId" },
                principalTable: "backup_chains",
                principalColumns: new[] { "Id", "TenantId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_backup_artifacts_backup_chains_ChainId_TenantId",
                table: "backup_artifacts");

            migrationBuilder.DropTable(
                name: "backup_chains");

            migrationBuilder.DropIndex(
                name: "IX_backup_artifacts_ChainId_TenantId",
                table: "backup_artifacts");

            migrationBuilder.DropIndex(
                name: "IX_backup_artifacts_TenantId_ChainId",
                table: "backup_artifacts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_backup_artifact_chain_lsn",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "AnchorBaseLsn",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "BackupFinishedAt",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "ChainId",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "DatabaseFamilyId",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "DifferentialBaseLsn",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "FirstLsn",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "ForkPointLsn",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "HasBulkLoggedData",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "IsCopyOnly",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "LastLsn",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "LastValidRestoreTime",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "RecoveryForkId",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "RecoveryModel",
                table: "backup_artifacts");

            migrationBuilder.DropColumn(
                name: "SourceDatabaseName",
                table: "backup_artifacts");
        }
    }
}
