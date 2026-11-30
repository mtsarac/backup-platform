using BackupPlatform.Domain.Identity;

namespace BackupPlatform.ManagedService.Administration;

public sealed record BackupDeletionOptions(TimeSpan GracePeriod);

public sealed record BackupDeletionState(DateTimeOffset? Deadline, bool Paused);

public interface IBackupDeletionStateStore
{
    Task<BackupDeletionState?> GetBackupDeletionStateAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupDeletionState?> SetBackupDeletionPausedAsync(TenantId tenantId, bool paused, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}
