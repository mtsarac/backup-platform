using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReplicaRepairRefusals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "replica_repair_refusals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    StorageProvider = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Code = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RefusedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_replica_repair_refusals", x => x.Id);
                    table.UniqueConstraint("AK_replica_repair_refusals_Id_TenantId", x => new { x.Id, x.TenantId });
                    table.CheckConstraint("ck_replica_repair_refusals_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_replica_repair_refusals_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_replica_repair_refusals_backup_artifacts_ArtifactId_TenantId",
                        columns: x => new { x.ArtifactId, x.TenantId },
                        principalTable: "backup_artifacts",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_replica_repair_refusals_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_replica_repair_refusals_ArtifactId_TenantId",
                table: "replica_repair_refusals",
                columns: new[] { "ArtifactId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_replica_repair_refusals_TenantId",
                table: "replica_repair_refusals",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "ux_replica_repair_refusals",
                table: "replica_repair_refusals",
                columns: new[] { "TenantId", "ArtifactId", "StorageConnectionId", "StorageProvider" },
                unique: true);

            foreach (var statement in TenantPolicyConvention.EnableStatements("replica_repair_refusals"))
            {
                migrationBuilder.Sql(statement);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in TenantPolicyConvention.DisableStatements("replica_repair_refusals"))
            {
                migrationBuilder.Sql(statement);
            }

            migrationBuilder.DropTable(
                name: "replica_repair_refusals");
        }
    }
}
