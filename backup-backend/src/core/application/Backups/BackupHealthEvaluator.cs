using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Application.Backups;

public sealed class BackupHealthEvaluator(IBackupHealthStore store, TimeProvider time)
{
    public static readonly TimeSpan CapacityMaximumAge = TimeSpan.FromDays(1);
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);

    public async Task<BackupJobHealth?> GetJobAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var evidence = await store.ReadAsync(tenantId, jobId, now, cancellationToken);
        return evidence.Count == 0 ? null : Evaluate(evidence[0], now);
    }

    public async Task<BackupHealthSummary> GetSummaryAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var evidence = await store.ReadAsync(tenantId, null, now, cancellationToken);
        var jobs = evidence.Select(item => Evaluate(item, now)).ToArray();
        double? average = jobs.Length == 0 ? null : Math.Round(jobs.Average(job => job.Score), 2);
        var anomalies = await store.ReadRecentSizeAnomaliesAsync(tenantId, now, cancellationToken);
        var critical = jobs.Count(job => job.State == BackupHealthState.Critical);
        var degraded = jobs.Count(job => job.State == BackupHealthState.Degraded);
        BackupHealthState? state = jobs.Length == 0 ? null : critical > 0 ? BackupHealthState.Critical : degraded > 0 ? BackupHealthState.Degraded : BackupHealthState.Healthy;
        return new(now, jobs.Length, average, state, jobs.Count(job => job.State == BackupHealthState.Healthy), degraded, critical, jobs,
            await store.ReadCapacityRisksAsync(tenantId, now, cancellationToken), anomalies.Items, anomalies.Total);
    }

    private static BackupJobHealth Evaluate(BackupHealthEvidence evidence, DateTimeOffset now)
    {
        var freshness = evidence.ChainState == BackupChainAdmissionState.Broken
            ? new BackupHealthFactor(0, 40, "Unavailable", "chain_broken")
            : Freshness(evidence.Job, evidence.LastSucceededAt, evidence.HasActiveRun, now).Factor;
        var required = Math.Max(1, evidence.Job.Configuration.RequiredVerifiedReplicaCount);
        var replicas = Math.Min(required, evidence.VerifiedReplicas);
        var replication = new BackupHealthFactor((int)Math.Floor(30d * replicas / required), 30, replicas >= required ? "Available" : "Degraded",
            replicas >= required ? "replicas_verified" : replicas == 0 ? "no_verified_replica" : "replicas_missing");
        var restore = evidence.LatestVerificationStatus switch
        {
            RestoreStatus.Failed or RestoreStatus.AgentLost => new BackupHealthFactor(0, 20, "Failed", "restore_failed"),
            RestoreStatus.Succeeded when evidence.LatestVerificationAt >= now.AddDays(-30) && evidence.LatestVerificationAt <= now => new(20, 20, "Passed", "restore_passed"),
            _ => new(20, 20, "Unavailable", "restore_unverified")
        };
        var capacity = Capacity(evidence.DestinationCapacity, now);
        var score = freshness.Score + replication.Score + restore.Score + capacity.Score;
        return new(evidence.Job.Id, evidence.Job.Name, score, Classify(score), now, new(freshness, replication, restore, capacity));
    }

    private const string StaleReason = "backup_stale";

    public static DateTimeOffset? StaleSince(BackupJob job, DateTimeOffset? lastSucceededAt, bool hasActiveRun, DateTimeOffset now) =>
        Freshness(job, lastSucceededAt, hasActiveRun, now).StaleSince;

    private static (BackupHealthFactor Factor, DateTimeOffset? StaleSince) Freshness(BackupJob job, DateTimeOffset? lastSucceededAt, bool hasActiveRun, DateTimeOffset now)
    {
        var schedule = job.FullEntry.Schedule;
        if (!schedule.Enabled) return (new(0, 40, "Unavailable", "schedule_unavailable"), null);
        var due = schedule.NextOccurrenceAfter(lastSucceededAt ?? job.CreatedAt);
        if (due is null) return (new(0, 40, "Unavailable", "schedule_unavailable"), null);
        if (!hasActiveRun && now - due.Value > StaleAfter) return (new(0, 40, "Degraded", StaleReason), due);
        return lastSucceededAt is null
            ? (new(0, 40, "Unavailable", "backup_missing"), null)
            : (new(40, 40, "Available", "backup_fresh"), null);
    }

    private static BackupHealthFactor Capacity(IReadOnlyList<StorageCapacitySnapshot?> snapshots, DateTimeOffset now)
    {
        if (snapshots.Count == 0) return new(10, 10, "Available", "capacity_available");
        if (snapshots.Any(snapshot => snapshot is null || !HasKnownCapacity(snapshot, now)))
            return new(0, 10, "Unavailable", "capacity_unavailable");
        var warning = false;
        foreach (var snapshot in snapshots)
        {
            var status = StorageCapacityStatus.Evaluate(snapshot!.TotalBytes, snapshot.UsedBytes, snapshot.FreeBytes);
            if (status == StorageCapacityStatus.Critical) return new(0, 10, "Critical", "capacity_critical");
            warning |= status == StorageCapacityStatus.Warning;
        }
        return warning ? new(5, 10, "Warning", "capacity_warning") : new(10, 10, "Available", "capacity_available");
    }

    public static bool HasKnownCapacity(StorageCapacitySnapshot snapshot, DateTimeOffset now) =>
        snapshot.Status is StorageCapacityStatus.Available or StorageCapacityStatus.Warning or StorageCapacityStatus.Critical &&
        snapshot.ReportedAt <= now && snapshot.ReportedAt >= now - CapacityMaximumAge &&
        snapshot.TotalBytes is > 0 && (snapshot.UsedBytes is not null || snapshot.FreeBytes is not null) &&
        (snapshot.UsedBytes is null || snapshot.UsedBytes >= 0 && snapshot.UsedBytes <= snapshot.TotalBytes) &&
        (snapshot.FreeBytes is null || snapshot.FreeBytes >= 0 && snapshot.FreeBytes <= snapshot.TotalBytes) &&
        (snapshot.UsedBytes is null || snapshot.FreeBytes is null || snapshot.UsedBytes == snapshot.TotalBytes - snapshot.FreeBytes);

    private static BackupHealthState Classify(double score) => score >= 80 ? BackupHealthState.Healthy : score >= 50 ? BackupHealthState.Degraded : BackupHealthState.Critical;
}
