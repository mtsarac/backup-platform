using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using static BackupPlatform.UnitTests.BackupRunTestSupport;

namespace BackupPlatform.UnitTests.Scheduling;

public sealed class BackupPlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);

    private static BackupPlanEntry Entry(string type, bool enabled = true) =>
        BackupPlanEntry.Create(type, BackupSchedule.Create(enabled, "0 3 * * *", "UTC", null, Now));

    [Fact]
    public void APlanNeedsExactlyOneFullEntry()
    {
        var missing = Assert.Throws<InvalidBackupScheduleException>(() => BackupPlan.EnsureValid([Entry(BackupTypes.Differential)]));
        Assert.Equal(("plan", "full_entry_required"), (missing.Field, missing.Code));

        var twice = Assert.Throws<InvalidBackupScheduleException>(() => BackupPlan.EnsureValid([Entry(BackupTypes.Full), Entry(BackupTypes.Full)]));
        Assert.Equal(("plan", "duplicate_entry"), (twice.Field, twice.Code));

        BackupPlan.EnsureValid([Entry(BackupTypes.Full), Entry(BackupTypes.Differential), Entry(BackupTypes.TransactionLog, enabled: false)]);
    }

    [Fact]
    public void AFileOrPostgreSqlJobIsNeverOfferedATypedEntry()
    {
        foreach (var engine in new[] { DatabaseEngines.PostgreSql, DatabaseEngines.FileSystem })
        {
            var rejected = Assert.Throws<InvalidBackupScheduleException>(() => BackupPlan.EnsureSupportedTypes(engine, [Entry(BackupTypes.Full), Entry(BackupTypes.TransactionLog)]));
            Assert.Equal(("plan", "typed_entry_unsupported"), (rejected.Field, rejected.Code));
            BackupPlan.EnsureSupportedTypes(engine, [Entry(BackupTypes.Full)]);
        }
        BackupPlan.EnsureSupportedTypes(DatabaseEngines.MsSql, [Entry(BackupTypes.Full), Entry(BackupTypes.Differential)]);
    }

    [Fact]
    public void ADisabledEntryKeepsItsSavedValuesWhenItIsChangedAgain()
    {
        var entry = BackupPlanEntry.Create(BackupTypes.Differential, BackupSchedule.Create(true, "*/15 * * * *", "Europe/Istanbul", TimeSpan.FromMinutes(5), Now));
        var disabled = entry.Change(entry.Schedule.Change(false, entry.Schedule.CronExpression, entry.Schedule.TimeZoneId, entry.Schedule.MissedRunGracePeriod, Now.AddHours(1)));
        var reenabled = disabled.Change(disabled.Schedule.Change(true, disabled.Schedule.CronExpression, disabled.Schedule.TimeZoneId, disabled.Schedule.MissedRunGracePeriod, Now.AddHours(2)));

        Assert.False(disabled.Schedule.Enabled);
        Assert.True(reenabled.Schedule.Enabled);
        Assert.Equal(("*/15 * * * *", "Europe/Istanbul", TimeSpan.FromMinutes(5)),
            (reenabled.Schedule.CronExpression, reenabled.Schedule.TimeZoneId, reenabled.Schedule.MissedRunGracePeriod));
    }

    [Fact]
    public void AJobDefaultsToADisabledFullEntryAndRejectsARemovedFullEntry()
    {
        var job = new BackupJob(Guid.NewGuid(), TenantId.New(), "job", AgentId.New(), Configuration(), Now);

        var full = Assert.Single(job.Plan);
        Assert.Equal(BackupTypes.Full, full.BackupType);
        Assert.False(full.Schedule.Enabled);

        var rejected = Assert.Throws<InvalidBackupScheduleException>(() => job.RemoveEntry(BackupTypes.Full));
        Assert.Equal("full_entry_required", rejected.Code);
    }
}
