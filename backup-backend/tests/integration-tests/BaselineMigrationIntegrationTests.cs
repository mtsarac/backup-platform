using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class BaselineMigrationIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task AFreshDatabaseAppliesTheBaselineFirstAndMatchesTheCurrentModel()
    {
        await using var context = fixture.CreateMigrationContext();
        Assert.Equal("Baseline", (await context.Database.GetAppliedMigrationsAsync()).Select(m => m[(m.IndexOf('_') + 1)..]).First());
        Assert.Equal(context.Database.GetMigrations().Count(), (await context.Database.GetAppliedMigrationsAsync()).Count());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(1L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM information_schema.columns WHERE table_schema = 'quartz' AND table_name = 'qrtz_triggers' AND column_name = 'fixed_delay'").SingleAsync());
        Assert.Equal(2L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM information_schema.columns WHERE table_schema = 'quartz' AND table_name = 'qrtz_fired_triggers' AND column_name IN ('occurrence_time', 'retry_attempt')").SingleAsync());
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task TheBaselineCarriesTheObjectsTheModelCannotExpress()
    {
        await using var context = fixture.CreateMigrationContext();
        Assert.Equal(15L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM pg_trigger WHERE NOT tgisinternal AND tgname LIKE 'trg\\_%'").SingleAsync());
        Assert.Equal(1L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM quota_policies WHERE \"IsDefault\"").SingleAsync());
        Assert.Equal(7L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM plans").SingleAsync());
        Assert.Equal(1L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM information_schema.schemata WHERE schema_name = 'quartz'").SingleAsync());
    }
}
