using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public sealed record ScheduledJobReference(TenantId TenantId, Guid JobId);

public sealed record BackupScheduleEvaluation(
    IReadOnlyList<BackupScheduleOccurrence> Recorded, Guid? CreatedRunId, AgentId? AgentToNotify, bool Deferred)
{
    public static BackupScheduleEvaluation Missing { get; } = new([], null, null, false);
}

public interface IBackupScheduleStore
{
    Task<BackupJob?> ModifyJobAsync(TenantId tenantId, Guid jobId, Action<BackupJob> change, CancellationToken cancellationToken, UserId? actor = null, DateTimeOffset? now = null, uint? expectedVersion = null);
    Task<BackupJob?> ArchiveJobAsync(TenantId tenantId, Guid jobId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IBackupSchedulePlatformStore
{
    Task<BackupScheduleEvaluation> EvaluateAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScheduledJobReference>> FindDueJobsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task<int> ExpireUnclaimedRunsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
}

public interface IBackupWorkSignal
{
    Task WorkAvailableAsync(AgentId agentId, CancellationToken cancellationToken);
}
