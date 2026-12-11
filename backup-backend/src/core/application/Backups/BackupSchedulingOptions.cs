using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Application.Backups;

public sealed class BackupSchedulingOptions
{
    public bool Enabled { get; init; } = true;

    public TimeSpan ReconcileInterval { get; init; } = TimeSpan.FromSeconds(30);

    public int SweepBatchSize { get; init; } = 200;

    public TimeSpan DefaultMissedRunGrace { get; init; } = BackupSchedule.DefaultGracePeriod;

    public bool AllowSecondPrecisionCron { get; init; }

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (ReconcileInterval < TimeSpan.FromSeconds(1)) problems.Add("ReconcileInterval must be at least one second.");
        if (SweepBatchSize < 1) problems.Add("SweepBatchSize must be at least 1.");
        if (DefaultMissedRunGrace < BackupSchedule.MinimumGracePeriod || DefaultMissedRunGrace > BackupSchedule.MaximumGracePeriod)
            problems.Add("DefaultMissedRunGrace must be between 1 minute and 7 days.");
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid backup scheduling options: " + string.Join(" ", problems));
    }
}
