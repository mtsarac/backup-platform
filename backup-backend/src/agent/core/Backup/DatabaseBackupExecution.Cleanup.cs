using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Backup;

internal sealed partial class DatabaseBackupExecution
{
    private void Hold(string fileName)
    {
        if (_usage is not null)
        {
            _holds.Add(_usage.Hold(fileName));
        }
    }

    private void ReleaseHolds()
    {
        foreach (var hold in _holds)
        {
            hold.Dispose();
        }

        _holds.Clear();
    }

    private void ReleaseJournal()
    {
        if (_retained is { HasUploads: false }) _retained.Release(_staging, _request.AttemptId);
    }

    private void CleanupAfterSuccess()
    {
        ReleaseJournal();
        var failed = DeleteStaged(StagedNames());
        if (failed)
        {
            _stagingCleanup = new StagingCleanup(StagingCleanupStatus.Failed, BackupPipelineReasons.StagingCleanupFailed);
            _warnings.Add(new BackupWarning(
                BackupPipelineReasons.StagingCleanupFailed,
                "The backup is stored and verified, but its staging file could not be removed."));
            return;
        }

        _stagingCleanup = new StagingCleanup(StagingCleanupStatus.Deleted);
    }

    private async Task CleanupAfterFailureAsync(bool cancelled, BackupFailure failure)
    {
        ReleaseJournal();

        if (_stagedFile is null)
        {
            return;
        }

        if (!cancelled && _request.StagingOnFailure == StagingFailurePolicy.Keep && failure.ReasonCode != BackupPipelineReasons.QuotaExceeded)
        {
            _stagingCleanup = new StagingCleanup(StagingCleanupStatus.Kept);
            return;
        }

        if (DeleteStaged(StagedNames()))
        {
            _stagingCleanup = new StagingCleanup(StagingCleanupStatus.Failed, BackupPipelineReasons.StagingCleanupFailed);
            _warnings.Add(new BackupWarning(BackupPipelineReasons.StagingCleanupFailed, "A staged backup file could not be removed and may still be present."));
            return;
        }

        _stagingCleanup = new StagingCleanup(StagingCleanupStatus.Deleted);
    }
    private bool DeleteStaged(IEnumerable<string> fileNames)
    {
        var stage = _tracker.Current ?? BackupExecutionStage.Preparing;
        var failed = false;
        foreach (var name in fileNames)
        {
            if (!_staging.TryDeleteFile(name))
            {
                failed = true;
                RecordCleanupFailure(stage, BackupPipelineReasons.StagingCleanupFailed, "A staged backup file could not be removed.", null);
            }
        }

        return failed;
    }

    private IEnumerable<string> StagedNames()
    {
        if (_request.ResumeTransfer && _retained is { } retained)
        {
            yield return retained.SourceFile.FileName;
            if (retained.Artifact.FileName != retained.SourceFile.FileName) yield return retained.Artifact.FileName;
            yield break;
        }
        if (_stagedFile is { } staged)
        {
            yield return staged.FileName;
        }

        if (_prepared is { IsSourceFile: false } prepared)
        {
            yield return prepared.FileName;
        }
    }

    private void RecordCleanupFailure(BackupExecutionStage stage, string reason, string message, Exception? exception)
    {
        DatabaseBackupPipeline.LogCleanupFailed(_logger, exception, stage, reason);
        _cleanupFailures.Add(new BackupFailure(BackupFailureKind.CleanupFailed, stage, reason, message));
    }
}
