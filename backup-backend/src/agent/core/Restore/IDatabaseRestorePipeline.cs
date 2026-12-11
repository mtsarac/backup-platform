using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Core.Restore;

public interface IDatabaseRestorePipeline
{
    Task<DatabaseRestorePipelineResult> RunRestoreAsync(
        DatabaseRestorePipelineRequest request,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken);

    Task<DatabaseRestorePipelineResult> RunDiscoveryAsync(
        RestoreDiscoveryRequest request,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken);
}
