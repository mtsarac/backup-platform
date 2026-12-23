using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(PlatformDbContext))]
    [Migration("20261223140000_TenantSpecialCasePolicies")]
    public partial class TenantSpecialCasePolicies : Migration
    {
        private static readonly string[] RetightenedTables =
        [
            "notification_events", "tenant_memberships", "tenants", "user_notifications"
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
            foreach (var table in RetightenedTables)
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
        }
    }
}
