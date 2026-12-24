using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record ScheduledJobReference(TenantId TenantId, Guid JobId);

public sealed record BackupScheduleEvaluation(
    IReadOnlyList<BackupScheduleOccurrence> Recorded, Guid? CreatedRunId, AgentId? AgentToNotify, bool Deferred, bool JobFound = true)
{
    public static BackupScheduleEvaluation Missing { get; } = new([], null, null, false, false);
}

public interface IBackupScheduleStore
{
    Task<IReadOnlyList<BackupScheduleOccurrence>> ListOccurrencesAsync(TenantId tenantId, Guid jobId, int limit, CancellationToken cancellationToken);
    Task<BackupJob?> ModifyJobAsync(TenantId tenantId, Guid jobId, Action<BackupJob> change, CancellationToken cancellationToken, UserId? actor = null, DateTimeOffset? now = null, uint? expectedVersion = null);
    Task<BackupJob?> ArchiveJobAsync(TenantId tenantId, Guid jobId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IBackupSchedulePlatformStore
{
    Task<BackupScheduleEvaluation> EvaluateAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScheduledJobReference>> FindDueJobsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupJob>> ListScheduledJobsAsync(CancellationToken cancellationToken);
    Task<int> ExpireUnclaimedRunsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
}

public sealed record BackupScheduleTarget(TenantId TenantId, Guid JobId, string Fingerprint, DateTimeOffset FireAt);

public sealed record BackupScheduleReconciliation(int Created, int Rewritten, int Removed, int Unchanged)
{
    public bool Changed => Created + Rewritten + Removed != 0;
}

public interface IBackupScheduleCoordinator
{
    Task SynchronizeAsync(Guid jobId, BackupScheduleTarget? desired, CancellationToken cancellationToken);

    Task<BackupScheduleReconciliation> ReconcileAsync(IReadOnlyCollection<BackupScheduleTarget> desired, CancellationToken cancellationToken);
}

public interface IBackupWorkSignal
{
    Task WorkAvailableAsync(AgentId agentId, CancellationToken cancellationToken);
}
