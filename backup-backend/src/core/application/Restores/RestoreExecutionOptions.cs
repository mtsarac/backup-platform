using BackupPlatform.Application.Backups;

namespace BackupPlatform.Application.Restores;

public sealed class RestoreExecutionOptions
{
    public TimeSpan LeaseDuration { get; init; } = BackupOrchestrator.LeaseDuration;

    public TimeSpan UnclaimedExpiry { get; init; } = TimeSpan.FromHours(1);

    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan RollbackRetention { get; init; } = TimeSpan.FromDays(7);

    public TimeSpan CleanupLeaseDuration { get; init; } = TimeSpan.FromMinutes(15);

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (LeaseDuration < TimeSpan.FromSeconds(30) || LeaseDuration > TimeSpan.FromHours(1)) problems.Add("LeaseDuration must be between 30 seconds and one hour.");
        if (UnclaimedExpiry < TimeSpan.FromMinutes(1) || UnclaimedExpiry > TimeSpan.FromDays(7)) problems.Add("UnclaimedExpiry must be between one minute and seven days.");
        if (SweepInterval < TimeSpan.FromSeconds(1)) problems.Add("SweepInterval must be at least one second.");
        if (RollbackRetention < TimeSpan.Zero || RollbackRetention > TimeSpan.FromDays(365)) problems.Add("RollbackRetention must be between zero and 365 days.");
        if (CleanupLeaseDuration < TimeSpan.FromMinutes(1) || CleanupLeaseDuration > TimeSpan.FromHours(6)) problems.Add("CleanupLeaseDuration must be between one minute and six hours.");
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid restore execution options: " + string.Join(" ", problems));
    }
}
