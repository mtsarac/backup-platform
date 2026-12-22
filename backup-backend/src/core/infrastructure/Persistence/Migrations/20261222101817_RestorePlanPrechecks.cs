using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RestorePlanPrechecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "restore_plan_prechecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    Plan = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SupersededByPrecheckId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_restore_plan_prechecks", x => x.Id);
                    table.UniqueConstraint("AK_restore_plan_prechecks_Id_TenantId", x => new { x.Id, x.TenantId });
                    table.CheckConstraint("ck_restore_plan_prechecks_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_restore_plan_prechecks_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_restore_plan_prechecks_backup_jobs_JobId_TenantId",
                        columns: x => new { x.JobId, x.TenantId },
                        principalTable: "backup_jobs",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_restore_plan_prechecks_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_restore_plan_prechecks_JobId_TenantId",
                table: "restore_plan_prechecks",
                columns: new[] { "JobId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_restore_plan_prechecks_TenantId",
                table: "restore_plan_prechecks",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_restore_plan_prechecks_TenantId_JobId_CreatedAt",
                table: "restore_plan_prechecks",
                columns: new[] { "TenantId", "JobId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "restore_plan_prechecks");
        }
    }
}
