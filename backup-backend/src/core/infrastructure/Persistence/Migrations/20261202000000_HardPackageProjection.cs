using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261202000000_HardPackageProjection")]
public sealed class HardPackageProjection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "PackageEnforced", table: "tenant_storage_usage", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.Sql("""UPDATE tenant_storage_usage SET "CalculatedAt" = '1970-01-01T00:00:00Z'""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "PackageEnforced", table: "tenant_storage_usage");
}
