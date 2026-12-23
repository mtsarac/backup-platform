using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261223120000_TenantRowLevelSecurityCapacityScope")]
    public partial class TenantRowLevelSecurityCapacityScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in TenantPolicyConvention.DisableStatements("backup_capacity_counters"))
            {
                migrationBuilder.Sql(statement);
            }
            foreach (var statement in TenantPolicyConvention.EnableStatements("backup_capacity_counters"))
            {
                migrationBuilder.Sql(statement);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
