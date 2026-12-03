using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BackupPlatform.IntegrationTests.ManagedService;

public sealed class BackupDeletionDeadlineMigrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task ADeadlineAlreadyInThePastStartsAtDeploymentWhileOneStillAheadIsKept()
    {
        await using var context = fixture.CreateMigrationContext();
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261130010000_BackupDeletionRecords");
        var now = DateTimeOffset.UtcNow;
        var ended = new Tenant(TenantId.New(), $"Ended {Guid.NewGuid():N}");
        var recentlyEnded = new Tenant(TenantId.New(), $"Recent {Guid.NewGuid():N}");
        var running = new Tenant(TenantId.New(), $"Running {Guid.NewGuid():N}");
        var none = new Tenant(TenantId.New(), $"None {Guid.NewGuid():N}");
        var runningEnd = now.AddDays(30).AddDays(90);
        await using (var seed = fixture.CreatePlatformContext())
        {
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tenants ("Id", "Name", "BackupDeletionPaused") VALUES ({ended.Id.Value}, {ended.Name}, false), ({recentlyEnded.Id.Value}, {recentlyEnded.Name}, false),
                    ({running.Id.Value}, {running.Name}, false), ({none.Id.Value}, {none.Name}, false);
                UPDATE tenants SET "BackupDeletionStartsAt" = {now.AddDays(-200)}, "BackupDeletionDeadline" = {now.AddDays(-110)} WHERE "Id" = {ended.Id.Value};
                UPDATE tenants SET "BackupDeletionStartsAt" = {now.AddDays(-1)}, "BackupDeletionDeadline" = {now.AddDays(89)} WHERE "Id" = {recentlyEnded.Id.Value};
                UPDATE tenants SET "BackupDeletionStartsAt" = {now.AddDays(30)}, "BackupDeletionDeadline" = {runningEnd} WHERE "Id" = {running.Id.Value};
                """);
        }

        await migrator.MigrateAsync();

        await using var read = fixture.CreatePlatformContext();
        var rows = await read.Tenants.AsNoTracking().Where(t => new[] { ended.Id, recentlyEnded.Id, running.Id, none.Id }.Contains(t.Id)).ToDictionaryAsync(t => t.Id);
        var floor = now.AddDays(90);
        Assert.True(rows[ended.Id].BackupDeletionDeadline >= floor);
        Assert.True(rows[recentlyEnded.Id].BackupDeletionDeadline >= floor);
        Assert.True(rows[ended.Id].BackupDeletionDeadline < DateTimeOffset.UtcNow.AddDays(90).AddMinutes(1));
        Assert.Equal(runningEnd.UtcDateTime, rows[running.Id].BackupDeletionDeadline!.Value.UtcDateTime, TimeSpan.FromMilliseconds(1));
        Assert.Null(rows[none.Id].BackupDeletionDeadline);
    }
}
