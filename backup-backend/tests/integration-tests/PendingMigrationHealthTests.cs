using System.Net;

namespace BackupPlatform.IntegrationTests;

public sealed class PendingMigrationHealthTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Readiness_fails_with_the_migrations_code_when_a_migration_is_pending()
    {
        await fixture.ExecuteAsync("""
            DELETE FROM "__EFMigrationsHistory"
            WHERE "MigrationId" = (SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1)
            """);
        await using var world = await HealthEndpointIntegrationTests.WorldWithConnections(fixture, fixture.ConnectionString, fixture.OwnerConnectionString);
        using var response = await world.Anonymous.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = AgentWorld.ReadJson(response);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        var checks = HealthEndpointIntegrationTests.Checks(body);
        Assert.Equal("pass", checks["database"]);
        Assert.Equal("fail", checks["migrations"]);
    }
}
