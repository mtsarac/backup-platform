using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.IntegrationTests;

public sealed class MigrationFactoryPlatformScopeIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData("20261226070000_MigrationPlatformScopeProbe")]
    [InlineData("20261226070001_MigrationPlatformScopeSuppressTransactionProbe")]
    public async Task ARealMigrationThroughTheFactorySeesRowsOfTwoTenantsAndRejectsAnOrphanForeignKey(string probeMigrationId)
    {
        await fixture.ExecuteAsync($$"""
            DELETE FROM public."__EFMigrationsHistory" WHERE "MigrationId" IN ('20261226070000_MigrationPlatformScopeProbe', '20261226070001_MigrationPlatformScopeSuppressTransactionProbe');
            ALTER TABLE public.notification_events DROP CONSTRAINT IF EXISTS ck_migration_probe_orphan;
            INSERT INTO public.tenants ("Id", "Name")
            VALUES ('10000000-0000-0000-0000-000000000001', 'Scope A-{{Guid.NewGuid():D}}'),
                   ('10000000-0000-0000-0000-000000000002', 'Scope B-{{Guid.NewGuid():D}}')
            ON CONFLICT ("Id") DO NOTHING;
            INSERT INTO public.notification_events ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectId", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt")
            VALUES ('{{Guid.NewGuid():D}}', '10000000-0000-0000-0000-000000000001', 'Test', 'Raised', 'Info', 'Test', '20000000-0000-0000-0000-000000000001', 'Test', '{}', '{{Guid.NewGuid():D}}', now(), now())
            ON CONFLICT ("Id") DO NOTHING;
            """);

        using (var factoryContext = PlatformDbContextFactory.CreateMigrationContext(fixture.OwnerConnectionString))
        {
            var options = new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(factoryContext.Database.GetConnectionString(), npgsql => npgsql.MigrationsAssembly(typeof(MigrationPlatformScopeProbe).Assembly))
                .Options;
            await using var context = PlatformDbContext.ForPlatformOperations(options);
            await context.GetService<IMigrator>().MigrateAsync(probeMigrationId);
        }
    }
}
