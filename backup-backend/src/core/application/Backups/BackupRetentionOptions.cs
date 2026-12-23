using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Application.Backups;

public sealed class BackupRetentionOptions
{
    public bool Enabled { get; init; } = true;

    public TimeSpan ScanInterval { get; init; } = TimeSpan.FromSeconds(30);

    public int BatchSize { get; init; } = 100;

    public int MaxBatchesPerCycle { get; init; } = 20;

    public int DeletionMarkPieceSize { get; init; } = 500;


    public bool DefaultRetentionEnabled { get; init; } = true;
    public TimeSpan DefaultKeepFor { get; init; } = TimeSpan.FromDays(30);
    public TimeSpan DefaultDeleteGracePeriod { get; init; } = TimeSpan.FromHours(24);


    public TimeSpan MinimumKeepFor { get; init; } = TimeSpan.FromHours(1);

    public TimeSpan MinimumDeleteGracePeriod { get; init; } = TimeSpan.FromHours(1);


    public TimeSpan DeleteLeaseDuration { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan DeleteRetryInitialDelay { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan DeleteRetryMaxDelay { get; init; } = TimeSpan.FromHours(1);

    public int DeletePermanentFailureAttempts { get; init; } = 6;

    public TimeSpan DeletionProbeBudget { get; init; } = TimeSpan.FromSeconds(30);


    public bool StorageSweepEnabled { get; init; } = true;
    public TimeSpan StorageSweepInterval { get; init; } = TimeSpan.FromHours(1);

    public TimeSpan OrphanMinimumAge { get; init; } = TimeSpan.FromHours(6);

    public TimeSpan PartialUploadMinimumAge { get; init; } = TimeSpan.FromHours(6);

    public int MaxSweepDeletionsPerRun { get; init; } = 1000;


    public TimeSpan ScheduleOccurrenceHistoryRetention { get; init; } = TimeSpan.FromDays(90);

    public TimeSpan ScheduleOccurrencePruneInterval { get; init; } = TimeSpan.FromHours(1);

    public int ScheduleOccurrencePruneBatchSize { get; init; } = 1000;

    public string? NodeId { get; init; }

    public string ResolveNodeId()
    {
        if (!string.IsNullOrWhiteSpace(NodeId)) return NodeId.Trim();
        var generated = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        return generated.Length <= 128 ? generated : generated[^128..];
    }

    public BackupRetentionPolicy DefaultPolicy() => new() { Enabled = DefaultRetentionEnabled, KeepFor = DefaultKeepFor, DeleteGracePeriod = DefaultDeleteGracePeriod };

    public TimeSpan DeleteRetryDelay(int failedAttempts)
    {
        var steps = Math.Clamp(failedAttempts - 1, 0, 30);
        var seconds = Math.Min(DeleteRetryMaxDelay.TotalSeconds, DeleteRetryInitialDelay.TotalSeconds * Math.Pow(2, steps));
        return TimeSpan.FromSeconds(seconds);
    }

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (ScanInterval < TimeSpan.FromSeconds(1)) problems.Add("ScanInterval must be at least one second.");
        if (BatchSize is < 1 or > 1000) problems.Add("BatchSize must be between 1 and 1000.");
        if (MaxBatchesPerCycle < 1) problems.Add("MaxBatchesPerCycle must be at least 1.");
        if (DeletionMarkPieceSize is < 1 or > 1000) problems.Add("DeletionMarkPieceSize must be between 1 and 1000.");
        if (MinimumKeepFor < BackupRetentionPolicy.MinimumKeepForLimit) problems.Add("MinimumKeepFor must be at least one second.");
        if (MinimumDeleteGracePeriod < BackupRetentionPolicy.MinimumDeleteGraceLimit) problems.Add("MinimumDeleteGracePeriod must be at least one second.");
        try { DefaultPolicy().Validate(); }
        catch (ArgumentException) { problems.Add("The default retention policy (DefaultKeepFor, DefaultDeleteGracePeriod) is out of range."); }
        if (DefaultRetentionEnabled && DefaultKeepFor < MinimumKeepFor) problems.Add("DefaultKeepFor must not be below MinimumKeepFor.");
        if (DefaultDeleteGracePeriod < MinimumDeleteGracePeriod) problems.Add("DefaultDeleteGracePeriod must not be below MinimumDeleteGracePeriod.");
        if (DeleteLeaseDuration < TimeSpan.FromSeconds(5)) problems.Add("DeleteLeaseDuration must be at least five seconds.");
        if (DeleteRetryInitialDelay < TimeSpan.FromSeconds(1)) problems.Add("DeleteRetryInitialDelay must be at least one second.");
        if (DeleteRetryMaxDelay < DeleteRetryInitialDelay) problems.Add("DeleteRetryMaxDelay must not be below DeleteRetryInitialDelay.");
        if (DeletePermanentFailureAttempts < 1) problems.Add("DeletePermanentFailureAttempts must be at least one.");
        if (StorageSweepInterval < TimeSpan.FromSeconds(1)) problems.Add("StorageSweepInterval must be at least one second.");
        if (OrphanMinimumAge < TimeSpan.FromSeconds(1)) problems.Add("OrphanMinimumAge must be at least one second.");
        if (PartialUploadMinimumAge < TimeSpan.FromSeconds(1)) problems.Add("PartialUploadMinimumAge must be at least one second.");
        if (MaxSweepDeletionsPerRun < 1) problems.Add("MaxSweepDeletionsPerRun must be at least 1.");
        if (ScheduleOccurrenceHistoryRetention < TimeSpan.FromSeconds(1)) problems.Add("ScheduleOccurrenceHistoryRetention must be at least one second.");
        if (ScheduleOccurrencePruneInterval < TimeSpan.FromSeconds(1)) problems.Add("ScheduleOccurrencePruneInterval must be at least one second.");
        if (ScheduleOccurrencePruneBatchSize is < 1 or > 10_000) problems.Add("ScheduleOccurrencePruneBatchSize must be between 1 and 10000.");
        return problems;
    }

    public void ThrowIfInvalid()
    {
        var problems = Validate();
        if (problems.Count != 0) throw new InvalidOperationException("Invalid backup retention options: " + string.Join(" ", problems));
    }
}
