using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.IntegrationTests;

public sealed class MigrationFactoryPlatformScopeIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task AnUpdateOverRowsOfTwoTenantsChangesBothThroughTheFactory()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await fixture.ExecuteAsync($"""
            INSERT INTO public.tenants ("Id", "Name") VALUES ('{tenantA:D}', 'A-{tenantA:D}'), ('{tenantB:D}', 'B-{tenantB:D}');
            """);

        await using var context = FactoryContext(fixture);
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE public.tenants SET "BackupDeletionPaused" = true WHERE "Id" IN ('{tenantA:D}', '{tenantB:D}');
            """;
        Assert.Equal(2, await command.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task AddingAForeignKeyOverAnOrphanRowFailsThroughTheFactory()
    {
        var tenant = Guid.NewGuid();
        var missingUser = Guid.NewGuid();
        await fixture.ExecuteAsync($$"""
            INSERT INTO public.tenants ("Id", "Name") VALUES ('{{tenant:D}}', 'Orphan-{{tenant:D}}');
            INSERT INTO public.notification_events ("Id", "TenantId", "Type", "Phase", "Severity", "SubjectKind", "SubjectId", "SubjectName", "FactsJson", "DedupKey", "OccurredAt", "CreatedAt")
            VALUES ('{{Guid.NewGuid():D}}', '{{tenant:D}}', 'Test', 'Raised', 'Info', 'Test', '{{missingUser:D}}', 'Test', '{}', '{{Guid.NewGuid():D}}', now(), now());
            """);

        await using var context = FactoryContext(fixture);
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            ALTER TABLE public.notification_events ADD CONSTRAINT ck_factory_orphan_guard
                FOREIGN KEY ("SubjectId") REFERENCES public.users ("Id");
            """;
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("23503", error.SqlState);
    }

    private static PlatformDbContext FactoryContext(PostgreSqlFixture fixture)
    {
        var original = Environment.GetEnvironmentVariable(PlatformConnectionString.MigrationVariable);
        Environment.SetEnvironmentVariable(PlatformConnectionString.MigrationVariable, fixture.OwnerConnectionString);
        try
        {
            return new PlatformDbContextFactory().CreateDbContext([]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PlatformConnectionString.MigrationVariable, original);
        }
    }
}
