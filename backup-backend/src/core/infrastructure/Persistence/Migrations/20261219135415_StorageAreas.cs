using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StorageAreas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "storage_areas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    RootDirectory = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    VolumeIdentity = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ReservedFreeBytes = table.Column<long>(type: "bigint", nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    MountCheckRequired = table.Column<bool>(type: "boolean", nullable: false),
                    MountSource = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_storage_areas", x => x.Id);
                    table.CheckConstraint("ck_storage_areas_id", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_storage_areas_mount", "(\"MountCheckRequired\" AND \"MountSource\" IS NOT NULL AND length(\"MountSource\") BETWEEN 1 AND 512) OR (NOT \"MountCheckRequired\" AND \"MountSource\" IS NULL)");
                    table.CheckConstraint("ck_storage_areas_name", "length(btrim(\"Name\")) BETWEEN 1 AND 100 AND \"NormalizedName\" = lower(btrim(\"Name\"))");
                    table.CheckConstraint("ck_storage_areas_reserved", "\"ReservedFreeBytes\" IS NULL OR \"ReservedFreeBytes\" >= 0");
                    table.CheckConstraint("ck_storage_areas_root", "length(\"RootDirectory\") BETWEEN 2 AND 1024 AND \"RootDirectory\" LIKE '/%'");
                    table.CheckConstraint("ck_storage_areas_volume", "length(\"VolumeIdentity\") BETWEEN 1 AND 256");
                });

            migrationBuilder.CreateIndex(
                name: "ux_storage_areas_name",
                table: "storage_areas",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_storage_areas_root",
                table: "storage_areas",
                column: "RootDirectory",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "storage_areas");
        }
    }
}
