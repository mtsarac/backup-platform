using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261222150000_TenantRowLevelSecurityGaps")]
    public partial class TenantRowLevelSecurityGaps : Migration
    {
        private static readonly string[] AddedTables =
        [
            "agent_logs", "backup_transfer_leases", "central_upload_sessions", "google_drive_staging_reservations",
            "job_credential_claims", "workspace_fences", "workspace_mount_access"
        ];

        private static readonly string[] RetightenedTables =
        [
            "backup_capacity_counters"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in RetightenedTables)
            {
                foreach (var statement in TenantPolicyConvention.DisableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }
            foreach (var table in AddedTables.Concat(RetightenedTables))
            {
                foreach (var statement in TenantPolicyConvention.EnableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in AddedTables.Reverse())
            {
                foreach (var statement in TenantPolicyConvention.DisableStatements(table))
                {
                    migrationBuilder.Sql(statement);
                }
            }
        }
    }
}
