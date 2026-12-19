using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreFinalization(DatabaseRestoreContext context)
{
    private readonly DatabaseRestoreContext _context = context;

    public async Task CleanUpVerificationDatabaseAsync()
    {
        if (_context.Request.Purpose != RestorePipelinePurpose.Verification || !_context.ExecuteStarted)
        {
            return;
        }

        try
        {
            if (_context.Provider is not IRestoreVerificationProvider verifier)
            {
                _context.VerificationCleanup = VerificationCleanup.Failed;
                _context.VerificationCleanupReason = RestorePipelineReasons.VerificationUnsupported;
                return;
            }

            _context.Tracker.Enter(RestoreExecutionStage.CleaningUp);
            using var bound = new CancellationTokenSource(DatabaseDropRequest.DefaultTimeout);
            var result = await verifier.DropDatabaseAsync(_context.Request.Connection, _context.Request.Credential,
                new DatabaseDropRequest(_context.Request.DatabaseName, DatabaseDropKind.VerificationDatabase), bound.Token).ConfigureAwait(false);
            _context.VerificationCleanup = result.Outcome switch
            {
                DatabaseDropOutcome.Dropped => VerificationCleanup.Dropped,
                DatabaseDropOutcome.NotFound => VerificationCleanup.NotCreated,
                _ => VerificationCleanup.Failed
            };
            _context.VerificationCleanupReason = _context.VerificationCleanup == VerificationCleanup.Failed ? result.ReasonCode ?? RestorePipelineReasons.CleanupFailed : null;
        }
        catch (Exception exception)
        {
            DatabaseRestorePipeline.LogCleanupFailed(_context.Logger, exception, _context.Tracker.Current ?? RestoreExecutionStage.CleaningUp, RestorePipelineReasons.CleanupFailed);
            _context.VerificationCleanup = VerificationCleanup.Failed;
            _context.VerificationCleanupReason = exception is OperationCanceledException ? RestorePipelineReasons.Timeout : RestorePipelineReasons.CleanupFailed;
        }

        if (_context.VerificationCleanup == VerificationCleanup.Failed)
        {
            _context.Warnings.Add(new BackupWarning(RestorePipelineReasons.CleanupFailed,
                "The disposable verification database could not be removed. The platform keeps the removal owed and retries it."));
        }
    }

    public void CleanUpStagedCopy()
    {
        if (_context.StagedName is null)
        {
            return;
        }

        if (_context.StagedFiles.Select(_context.Staging.TryDeleteFile).ToArray().All(deleted => deleted))
        {
            _context.StagingCleanup = new StagingCleanup(StagingCleanupStatus.Deleted);
            return;
        }

        _context.StagingCleanup = new StagingCleanup(StagingCleanupStatus.Failed, RestorePipelineReasons.StagingCleanupFailed);
        _context.Warnings.Add(new BackupWarning(
            RestorePipelineReasons.StagingCleanupFailed,
            "The staged copy of the backup could not be removed and may still be present on the agent."));
        DatabaseRestorePipeline.LogCleanupFailed(_context.Logger, null, _context.Tracker.Current ?? RestoreExecutionStage.Preparing, RestorePipelineReasons.StagingCleanupFailed);
    }
}
