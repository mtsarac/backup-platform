using BackupPlatform.Domain.Backups;
using Npgsql;

namespace BackupPlatform.IntegrationTests.Scheduling;

public sealed class BackupPlanPersistenceTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    private readonly ScheduleKit _kit = new(fixture);

    [Fact]
    public async Task APlanRoundTripsWithOneRowPerTypeAndADisabledEntryKeepsItsValues()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);

        var differential = BackupPlanEntry.Create(BackupTypes.Differential, BackupSchedule.Create(false, "0 */6 * * *", "Europe/Istanbul", TimeSpan.FromMinutes(15), ScheduleKit.H(1)));
        await _kit.Store().ModifyJobAsync(job.TenantId, job.Id, target => target.ChangePlan([target.FullEntry, differential]), default);

        var loaded = await _kit.JobAsync(job);
        Assert.Equal(2, loaded.Plan.Count);
        var saved = loaded.Entry(BackupTypes.Differential)!;
        Assert.Equal(("0 */6 * * *", "Europe/Istanbul", TimeSpan.FromMinutes(15), false),
            (saved.Schedule.CronExpression, saved.Schedule.TimeZoneId, saved.Schedule.MissedRunGracePeriod, saved.Schedule.Enabled));

        await Assert.ThrowsAsync<InvalidBackupScheduleException>(() => _kit.Store().ModifyJobAsync(job.TenantId, job.Id, target =>
            target.ChangeEntry(BackupTypes.Differential, target.Entry(BackupTypes.Differential)!.Schedule.Change(true, "0 */6 * * *", "Europe/Istanbul", TimeSpan.FromMinutes(15), ScheduleKit.H(2))), default));
        await _kit.Store().ModifyJobAsync(job.TenantId, job.Id, target => target.Reconfigure(target.Configuration with { CopyOnly = false }), default);
        await _kit.Store().ModifyJobAsync(job.TenantId, job.Id, target =>
            target.ChangeEntry(BackupTypes.Differential, target.Entry(BackupTypes.Differential)!.Schedule.Change(true, "0 */6 * * *", "Europe/Istanbul", TimeSpan.FromMinutes(15), ScheduleKit.H(2))), default);

        var reenabled = (await _kit.JobAsync(job)).Entry(BackupTypes.Differential)!;
        Assert.True(reenabled.Schedule.Enabled);
        Assert.Equal(("0 */6 * * *", "Europe/Istanbul"), (reenabled.Schedule.CronExpression, reenabled.Schedule.TimeZoneId));
    }

    [Fact]
    public async Task APlanOfAnotherTenantIsNeitherReadNorChanged()
    {
        var owner = await _kit.Runs.AddAgentAsync();
        var stranger = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(owner, cron: "0 4 * * *");

        Assert.Null(await _kit.Runs.Store().GetJobAsync(stranger.TenantId, job.Id, default));
        Assert.Null(await _kit.Store().ModifyJobAsync(stranger.TenantId, job.Id, target => target.ChangeEntry(BackupTypes.Full,
            target.FullEntry.Schedule.Change(true, "5 * * * *", "UTC", null, ScheduleKit.H(1))), default));

        Assert.Equal("0 4 * * *", (await _kit.JobAsync(job)).FullEntry.Schedule.CronExpression);
    }

    [Fact]
    public async Task ThePlanTableHasOneRowPerJobAndType()
    {
        var agent = await _kit.Runs.AddAgentAsync();
        var job = await _kit.AddJobAsync(agent);

        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => _kit.Database.ExecuteAsync($"""
            INSERT INTO backup_plan_entries ("JobId", "BackupType", "ScheduleEnabled", "ScheduleCron", "ScheduleTimeZone", "ScheduleMissedRunGrace", "ScheduleEffectiveFrom")
            VALUES ('{job.Id}', 'Full', false, '0 3 * * *', 'UTC', interval '30 minutes', now())
            """));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
    }
}
