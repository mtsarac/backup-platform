namespace BackupPlatform.Domain.Backups;

public sealed class BackupPlanEntry
{
    private BackupPlanEntry() { BackupType = null!; Schedule = null!; }

    private BackupPlanEntry(string backupType, BackupSchedule schedule)
    {
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        ArgumentNullException.ThrowIfNull(schedule);
        BackupType = backupType;
        Schedule = schedule;
    }

    public string BackupType { get; private set; }
    public BackupSchedule Schedule { get; private set; }

    public bool IsFull => BackupType == BackupTypes.Full;

    public static BackupPlanEntry Create(string backupType, BackupSchedule schedule) => new(backupType, schedule);

    public BackupPlanEntry Change(BackupSchedule schedule) => new(BackupType, schedule);
}

public static class BackupPlan
{
    public const string DefaultCron = "0 2 * * *";
    public const string DefaultDifferentialCron = "0 */6 * * *";
    public const string DefaultTransactionLogCron = "*/15 * * * *";
    public const string DefaultTimeZone = "UTC";

    public static string DefaultCronFor(string backupType) => backupType switch
    {
        BackupTypes.Differential => DefaultDifferentialCron,
        BackupTypes.TransactionLog => DefaultTransactionLogCron,
        _ => DefaultCron
    };
    public static readonly string[] Types = [BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog];

    public static BackupPlanEntry DefaultFull(DateTimeOffset now) =>
        BackupPlanEntry.Create(BackupTypes.Full, BackupSchedule.Create(false, DefaultCron, DefaultTimeZone, null, now));

    public static void EnsureValid(IEnumerable<BackupPlanEntry> entries)
    {
        var types = entries.Select(entry => entry.BackupType).ToArray();
        if (types.Any(type => !BackupTypes.IsKnown(type)))
            throw new InvalidBackupScheduleException("plan", "unknown_type", "The plan names an unknown backup type.");
        if (types.Distinct(StringComparer.Ordinal).Count() != types.Length)
            throw new InvalidBackupScheduleException("plan", "duplicate_entry", "The plan has one entry per backup type.");
        if (types.Count(type => type == BackupTypes.Full) != 1)
            throw new InvalidBackupScheduleException("plan", "full_entry_required", "The plan needs exactly one full entry.");
        if (IsChainPlan(entries) && !entries.Single(entry => entry.BackupType == BackupTypes.Full).Schedule.Enabled)
            throw new InvalidBackupScheduleException("plan", "full_schedule_required", "A chain plan needs an enabled full backup schedule.");
    }

    public static void EnsureSupportedTypes(string engine, IEnumerable<BackupPlanEntry> entries)
    {
        if (engine != DatabaseEngines.MsSql && entries.Any(entry => !entry.IsFull))
            throw new InvalidBackupScheduleException("plan", "typed_entry_unsupported", "Only a SQL Server job has differential or transaction log entries.");
    }
    public static bool IsChainPlan(IEnumerable<BackupPlanEntry> entries) =>
        entries.Any(entry => !entry.IsFull && entry.Schedule.Enabled);

    public static int Priority(string backupType) => Array.IndexOf(Types, backupType);

    public static DateTimeOffset? NextOccurrence(IEnumerable<BackupPlanEntry> entries, DateTimeOffset now)
    {
        DateTimeOffset? next = null;
        foreach (var entry in entries)
        {
            if (!entry.Schedule.Enabled || entry.Schedule.NextOccurrenceAfter(now) is not { } occurrence) continue;
            if (next is null || occurrence < next) next = occurrence;
        }
        return next;
    }

    public static void EnsureCopyOnlyCompatible(IEnumerable<BackupPlanEntry> entries, bool copyOnly)
    {
        if (copyOnly && IsChainPlan(entries))
            throw new InvalidBackupScheduleException("copyOnly", "chain_copy_only", "A backup chain cannot be copy-only; turn copy-only off first.");
    }
}

