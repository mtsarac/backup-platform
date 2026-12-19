using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BackupPlatform.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RuntimeRoleProvisioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                GRANT USAGE ON SCHEMA public TO backup_platform_runtime;
                GRANT USAGE ON SCHEMA quartz TO backup_platform_runtime;
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO backup_platform_runtime;
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA quartz TO backup_platform_runtime;
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO backup_platform_runtime;
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA quartz TO backup_platform_runtime;
                GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO backup_platform_runtime;
                REVOKE ALL PRIVILEGES ON TABLE public."__EFMigrationsHistory" FROM backup_platform_runtime;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO backup_platform_runtime;
                ALTER DEFAULT PRIVILEGES IN SCHEMA quartz GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO backup_platform_runtime;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO backup_platform_runtime;
                ALTER DEFAULT PRIVILEGES IN SCHEMA quartz GRANT USAGE, SELECT ON SEQUENCES TO backup_platform_runtime;
                ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT EXECUTE ON FUNCTIONS TO backup_platform_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
