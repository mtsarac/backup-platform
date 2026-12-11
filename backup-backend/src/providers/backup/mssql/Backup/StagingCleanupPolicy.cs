using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.BackupProviders.MSSQL.Backup;

internal enum StagingCleanupAction
{
    None = 0,
    Delete,
    Keep
}

internal enum ExecutionEnd
{
    Succeeded = 0,
    Cancelled,
    BackupFailed,
    VerificationFailed
}

internal static class StagingCleanupPolicy
{
    public static StagingCleanupAction Decide(ExecutionEnd end, StagingFailurePolicy onFailure, bool backupWasIssued) =>
        !backupWasIssued ? StagingCleanupAction.None
        : end switch
        {
            ExecutionEnd.Succeeded => StagingCleanupAction.None,
            ExecutionEnd.VerificationFailed when onFailure == StagingFailurePolicy.Keep => StagingCleanupAction.Keep,
            _ => StagingCleanupAction.Delete
        };

    public static (StagingCleanup Cleanup, BackupWarning? Warning) Describe(StagingCleanupAction action, bool fileExisted, bool deleted)
    {
        if (action == StagingCleanupAction.None || !fileExisted)
        {
            return (StagingCleanup.NotNeeded, null);
        }

        if (action == StagingCleanupAction.Keep)
        {
            return (new StagingCleanup(StagingCleanupStatus.Kept), null);
        }

        return deleted
            ? (new StagingCleanup(StagingCleanupStatus.Deleted), null)
            : (new StagingCleanup(StagingCleanupStatus.Failed, "staging-delete-failed"),
                new BackupWarning(
                    SqlServerBackupWarningCodes.StagingCleanupFailed,
                    "The partial staged file could not be removed and may remain in the staging directory."));
    }
}
