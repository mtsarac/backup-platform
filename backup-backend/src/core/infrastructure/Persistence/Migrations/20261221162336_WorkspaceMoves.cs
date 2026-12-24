using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkspaceMoves : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "workspace_moves",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceAreaId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetAreaId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    CleanupState = table.Column<int>(type: "integer", nullable: false),
                    Phase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    CopiedBytes = table.Column<long>(type: "bigint", nullable: false),
                    VerifiedBytes = table.Column<long>(type: "bigint", nullable: false),
                    ReservedBytes = table.Column<long>(type: "bigint", nullable: false),
                    StagingIdentity = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CommittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_moves", x => x.Id);
                    table.CheckConstraint("ck_workspace_moves_areas", "\"SourceAreaId\" <> \"TargetAreaId\"");
                    table.CheckConstraint("ck_workspace_moves_bytes", "\"CopiedBytes\" >= 0 AND \"VerifiedBytes\" >= 0 AND \"ReservedBytes\" >= 0 AND \"CopiedBytes\" <= \"TotalBytes\" AND \"VerifiedBytes\" <= \"TotalBytes\" AND \"ReservedBytes\" <= \"TotalBytes\"");
                    table.CheckConstraint("ck_workspace_moves_workspace", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_workspace_moves_storage_areas_SourceAreaId",
                        column: x => x.SourceAreaId,
                        principalTable: "storage_areas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_workspace_moves_storage_areas_TargetAreaId",
                        column: x => x.TargetAreaId,
                        principalTable: "storage_areas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_workspace_moves_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_workspace_moves_source",
                table: "workspace_moves",
                column: "SourceAreaId");

            migrationBuilder.CreateIndex(
                name: "ix_workspace_moves_target",
                table: "workspace_moves",
                column: "TargetAreaId");

            migrationBuilder.CreateIndex(
                name: "ux_workspace_moves_active",
                table: "workspace_moves",
                column: "TenantId",
                unique: true,
                filter: "\"State\" NOT IN (6, 7)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "workspace_moves");
        }
    }
}
