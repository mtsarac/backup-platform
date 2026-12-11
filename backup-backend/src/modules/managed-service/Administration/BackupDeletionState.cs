using BackupPlatform.Domain.Identity;

namespace BackupPlatform.ManagedService.Administration;

public sealed record BackupDeletionOptions(TimeSpan GracePeriod)
{
    public bool Enabled { get; init; } = true;
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan FirstWarning => GracePeriod * 30 / 90;
    public TimeSpan FinalWarning => GracePeriod * 7 / 90;
}

public sealed record BackupDeletionState(DateTimeOffset? Deadline, bool Paused);

public sealed record BackupDeletionRecordView(Guid ArtifactId, Guid JobId, long SizeBytes, DateTimeOffset CreatedAt, DateTimeOffset DeletedAt, string Reason);

public sealed record BackupDeletionReport(int Warnings, int ArtifactsRequested, int Recorded);

public interface IBackupDeletionStateStore
{
    Task<BackupDeletionState?> GetBackupDeletionStateAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupDeletionState?> SetBackupDeletionPausedAsync(TenantId tenantId, bool paused, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupDeletionRecordView>> ListBackupDeletionRecordsAsync(TenantId tenantId, int limit, CancellationToken cancellationToken);
}

public interface IBackupDeletionService
{
    Task<BackupDeletionReport> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
