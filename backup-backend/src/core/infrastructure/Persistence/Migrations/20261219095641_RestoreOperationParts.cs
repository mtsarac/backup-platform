using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RestoreOperationParts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ChainId",
                table: "restore_operations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EffectiveTargetTime",
                table: "restore_operations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RequestedTargetTime",
                table: "restore_operations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "restore_parts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    ArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReplicaId = table.Column<Guid>(type: "uuid", nullable: false),
                    BackupType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    FirstLsn = table.Column<decimal>(type: "numeric(25,0)", nullable: true),
                    LastLsn = table.Column<decimal>(type: "numeric(25,0)", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_restore_parts", x => x.Id);
                    table.UniqueConstraint("AK_restore_parts_Id_TenantId", x => new { x.Id, x.TenantId });
                    table.CheckConstraint("ck_restore_parts_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_restore_parts_lsn", "(\"FirstLsn\" IS NULL AND \"LastLsn\" IS NULL) OR (\"FirstLsn\" >= 0 AND \"LastLsn\" >= \"FirstLsn\")");
                    table.CheckConstraint("ck_restore_parts_ordinal", "\"Ordinal\" >= 1");
                    table.CheckConstraint("ck_restore_parts_outcome", "\"Outcome\" IN ('Pending','Applied','Failed','Cancelled')");
                    table.CheckConstraint("ck_restore_parts_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_restore_parts_terminal", "(\"Outcome\" = 'Pending') = (\"CompletedAt\" IS NULL)");
                    table.CheckConstraint("ck_restore_parts_type", "\"BackupType\" IN ('Full','Differential','TransactionLog')");
                    table.ForeignKey(
                        name: "FK_restore_parts_backup_artifacts_ArtifactId_TenantId",
                        columns: x => new { x.ArtifactId, x.TenantId },
                        principalTable: "backup_artifacts",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_restore_parts_backup_replicas_ReplicaId_TenantId",
                        columns: x => new { x.ReplicaId, x.TenantId },
                        principalTable: "backup_replicas",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_restore_parts_restore_operations_OperationId_TenantId",
                        columns: x => new { x.OperationId, x.TenantId },
                        principalTable: "restore_operations",
                        principalColumns: new[] { "Id", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_restore_parts_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_restore_parts_ArtifactId_TenantId",
                table: "restore_parts",
                columns: new[] { "ArtifactId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_restore_parts_OperationId_TenantId",
                table: "restore_parts",
                columns: new[] { "OperationId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_restore_parts_ReplicaId_TenantId",
                table: "restore_parts",
                columns: new[] { "ReplicaId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_restore_parts_TenantId",
                table: "restore_parts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_restore_parts_TenantId_OperationId_Ordinal",
                table: "restore_parts",
                columns: new[] { "TenantId", "OperationId", "Ordinal" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "restore_parts");

            migrationBuilder.DropColumn(
                name: "ChainId",
                table: "restore_operations");

            migrationBuilder.DropColumn(
                name: "EffectiveTargetTime",
                table: "restore_operations");

            migrationBuilder.DropColumn(
                name: "RequestedTargetTime",
                table: "restore_operations");
        }
    }
}
