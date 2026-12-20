using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RestorePinSets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_restore_replica_pins_OperationId_TenantId",
                table: "restore_replica_pins");

            migrationBuilder.AddColumn<int>(
                name: "Ordinal",
                table: "restore_replica_pins",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_restore_replica_pins_OperationId_Ordinal_TenantId",
                table: "restore_replica_pins",
                columns: new[] { "OperationId", "Ordinal", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_restore_replica_pins_OperationId_TenantId",
                table: "restore_replica_pins",
                columns: new[] { "OperationId", "TenantId" });

            migrationBuilder.Sql("""
                ALTER TABLE restore_replica_pins ADD CONSTRAINT ck_restore_replica_pins_ordinal CHECK ("Ordinal" >= 1);
                CREATE OR REPLACE FUNCTION public.restore_fallback_pin_guard()
                 RETURNS trigger
                 LANGUAGE plpgsql
                AS $function$
                DECLARE
                    operation restore_operations%ROWTYPE;
                    replica backup_replicas%ROWTYPE;
                    expected_artifact uuid;
                BEGIN
                    IF OLD."ReleasedAt" IS NOT NULL OR NEW."ReleasedAt" IS NOT NULL
                       OR NEW."OperationId" IS DISTINCT FROM OLD."OperationId" OR NEW."TenantId" IS DISTINCT FROM OLD."TenantId"
                       OR NEW."Ordinal" IS DISTINCT FROM OLD."Ordinal" THEN
                        RAISE EXCEPTION 'A released restore pin cannot be moved.' USING ERRCODE = '23514';
                    END IF;
                    SELECT * INTO operation FROM restore_operations WHERE "Id" = NEW."OperationId" AND "TenantId" = NEW."TenantId";
                    SELECT "ArtifactId" INTO expected_artifact FROM restore_parts
                        WHERE "OperationId" = NEW."OperationId" AND "TenantId" = NEW."TenantId" AND "Ordinal" = NEW."Ordinal";
                    IF expected_artifact IS NULL THEN expected_artifact := operation."ArtifactId"; END IF;
                    SELECT * INTO replica FROM backup_replicas WHERE "Id" = NEW."ReplicaId" AND "TenantId" = NEW."TenantId"
                        AND "ArtifactId" = expected_artifact FOR UPDATE;
                    IF operation."Id" IS NULL OR operation."Status" NOT IN ('Pending', 'Leased') OR operation."StartedAt" IS NOT NULL
                       OR operation."CancellationRequestedAt" IS NOT NULL OR replica."Id" IS NULL
                       OR replica."Status" NOT IN ('Available', 'DeletePending') OR replica."VerificationState" <> 'Verified' THEN
                        RAISE EXCEPTION 'An ineligible restore source cannot be pinned.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END $function$
                ;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_restore_replica_pins_OperationId_Ordinal_TenantId",
                table: "restore_replica_pins");

            migrationBuilder.DropIndex(
                name: "IX_restore_replica_pins_OperationId_TenantId",
                table: "restore_replica_pins");

            migrationBuilder.DropColumn(
                name: "Ordinal",
                table: "restore_replica_pins");

            migrationBuilder.CreateIndex(
                name: "IX_restore_replica_pins_OperationId_TenantId",
                table: "restore_replica_pins",
                columns: new[] { "OperationId", "TenantId" },
                unique: true);
        }
    }
}
