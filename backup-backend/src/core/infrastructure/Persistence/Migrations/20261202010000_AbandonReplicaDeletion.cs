using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261202010000_AbandonReplicaDeletion")]
public sealed class AbandonReplicaDeletion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(name: "DeleteAbandonedAt", table: "backup_replicas", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddCheckConstraint(name: "ck_backup_replica_abandoned", table: "backup_replicas", sql: "\"DeleteAbandonedAt\" IS NULL OR (\"Status\" = 'DeleteFailed' AND \"DeleteNextAttemptAt\" IS NULL)");
        migrationBuilder.DropCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas");
        migrationBuilder.AddCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas", sql: ReplicaLifecycleSql.Check);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas");
        migrationBuilder.AddCheckConstraint(name: "ck_backup_replica_lifecycle", table: "backup_replicas", sql: ReplicaLifecycleSql.PriorCheck);
        migrationBuilder.DropCheckConstraint(name: "ck_backup_replica_abandoned", table: "backup_replicas");
        migrationBuilder.DropColumn(name: "DeleteAbandonedAt", table: "backup_replicas");
    }
}
