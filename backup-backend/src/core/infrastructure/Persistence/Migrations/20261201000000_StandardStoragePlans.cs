using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.Infrastructure.Persistence.Migrations;

/// <summary>
/// The five standard packages (1, 2, 5, 20 and 50 GB, decimal) exist with exact byte limits on a fresh database and on an upgraded one.
/// A plan of the same name keeps its id, enabled flag and subscriptions; only a wrong limit is corrected.
/// </summary>
[DbContext(typeof(PlatformDbContext))]
[Migration("20261201000000_StandardStoragePlans")]
public sealed class StandardStoragePlans : Migration
{
    /// <summary>Idempotent: running it again changes nothing once the limits are exact. A renamed plan never blocks it.</summary>
    public const string SeedSql = """
        WITH standard ("Id", "Name", "NormalizedName", "StorageLimitBytes") AS (
            VALUES ('61ff8c7d-5cf1-5b91-8be8-a9e25d5f53ea'::uuid, '1 GB', '1 gb', 1000000000::bigint),
                   ('0b7f3c52-8d41-5e6a-9c13-7a2e5d4f8b60'::uuid, '2 GB', '2 gb', 2000000000::bigint),
                   ('a6a9a7d1-293a-5ec9-a30f-603428c86559'::uuid, '5 GB', '5 gb', 5000000000::bigint),
                   ('bd58c99e-3efa-5c02-920c-b54e1230f3e6'::uuid, '20 GB', '20 gb', 20000000000::bigint),
                   ('d94e2a17-5c08-5b3d-8f61-3e9a7c1d2b45'::uuid, '50 GB', '50 gb', 50000000000::bigint)),
        corrected AS (
            UPDATE plans SET "StorageLimitBytes" = standard."StorageLimitBytes", "UpdatedAt" = now()
            FROM standard
            WHERE plans."NormalizedName" = standard."NormalizedName" AND plans."StorageLimitBytes" IS DISTINCT FROM standard."StorageLimitBytes"
            RETURNING plans."Id")
        INSERT INTO plans ("Id", "Name", "NormalizedName", "Enabled", "StorageLimitBytes", "QuotaPolicyReference", "PolicyConfigurationVersion", "IsSystem", "SystemKey", "CreatedAt", "UpdatedAt")
        SELECT CASE WHEN EXISTS (SELECT 1 FROM plans WHERE plans."Id" = standard."Id") THEN gen_random_uuid() ELSE standard."Id" END,
               standard."Name", standard."NormalizedName", TRUE, standard."StorageLimitBytes", NULL, 1, FALSE, NULL, now(), now()
        FROM standard
        WHERE NOT EXISTS (SELECT 1 FROM plans WHERE plans."NormalizedName" = standard."NormalizedName");
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(SeedSql);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Seed data a subscription may already reference; nothing to undo.
    }
}
