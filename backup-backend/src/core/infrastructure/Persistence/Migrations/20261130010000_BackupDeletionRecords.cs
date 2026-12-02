using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261130010000_BackupDeletionRecords")]
public sealed class BackupDeletionRecords : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "backup_deletion_records",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: false),
                ArtifactId = table.Column<Guid>(type: "uuid", nullable: false),
                SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_backup_deletion_records", x => x.Id));
        migrationBuilder.CreateIndex(name: "ux_backup_deletion_records_artifact", table: "backup_deletion_records", column: "ArtifactId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_backup_deletion_records_TenantId_DeletedAt", table: "backup_deletion_records", columns: ["TenantId", "DeletedAt"]);
        migrationBuilder.DropCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas");
        migrationBuilder.AddCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas", sql: ReplicaLifecycleSql.PriorCheck);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM backup_replicas WHERE "DeleteReason" = 'PlanExpired') OR EXISTS (SELECT 1 FROM backup_deletion_records) THEN
                    RAISE EXCEPTION 'Cannot remove backup deletion records while they or plan-expiry deletions exist';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(name: "backup_deletion_records");
        migrationBuilder.DropCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas");
        migrationBuilder.AddCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas", sql: ReplicaLifecycleSql.PriorCheck.Replace(",'PlanExpired'", ""));
    }
}
