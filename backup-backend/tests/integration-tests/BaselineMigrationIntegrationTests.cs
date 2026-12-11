using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.IntegrationTests;

public sealed class BaselineMigrationIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task AFreshDatabaseAppliesTheBaselineFirstAndMatchesTheCurrentModel()
    {
        await using var context = fixture.CreateMigrationContext();
        // The baseline is always first; later migrations are incremental and must all be applied on a fresh database.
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
        // 16 in the baseline, minus the three Support Session triggers removed with it, plus the two membership/role guards of the two-role model.
        Assert.Equal(15L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM pg_trigger WHERE NOT tgisinternal AND tgname LIKE 'trg\\_%'").SingleAsync());
        Assert.Equal(1L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM quota_policies WHERE \"IsDefault\"").SingleAsync());
        // Five in the baseline (1, 5, 10 and 20 GB and the legacy plan) plus the 2 and 50 GB plans of StandardStoragePlans.
        Assert.Equal(7L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM plans").SingleAsync());
        Assert.Equal(1L, await context.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM information_schema.schemata WHERE schema_name = 'quartz'").SingleAsync());
    }
}
