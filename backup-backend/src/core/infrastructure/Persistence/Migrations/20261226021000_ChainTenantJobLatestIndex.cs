using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChainTenantJobLatestIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DatabaseSessionSettings.MigrationPlatformScopeSql);

            migrationBuilder.CreateIndex(
                name: "ix_backup_chains_tenant_job_latest",
                table: "backup_chains",
                columns: new[] { "TenantId", "JobId", "CreatedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DatabaseSessionSettings.MigrationPlatformScopeSql);

            migrationBuilder.DropIndex(
                name: "ix_backup_chains_tenant_job_latest",
                table: "backup_chains");
        }
    }
}
