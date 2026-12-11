using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Core.Backup;

public interface IDatabaseBackupPipeline
{
    Task<DatabaseBackupPipelineResult> RunFullBackupAsync(
        DatabaseBackupPipelineRequest request,
        IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken);
}
