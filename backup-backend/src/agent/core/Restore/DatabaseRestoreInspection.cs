using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreInspection(DatabaseRestoreContext context)
{
    private readonly DatabaseRestoreContext _context = context;

    public async Task InspectAsync(IDatabaseRestoreProvider provider, CancellationToken cancellationToken)
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.InspectingBackup;
        _context.Tracker.Enter(stage);

        RestoreInspectionResult result;
        try
        {
            result = await provider.InspectBackupAsync(
                _context.Request.Connection,
                _context.Request.Credential,
                new RestoreInspectionRequest(_context.Request.Staging.ServerDirectory.Combine(_context.StagedName!), _context.Request.VerifyBackup, _context.Request.VerifyTimeout,
                    new AgentPath(_context.Staging.FilePath(_context.StagedName!))),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.InternalError, RestorePipelineReasons.InspectionError,
                "The backup could not be inspected. Details are in the agent log.", exception);
        }

        _context.Warnings.AddRange(result.Warnings);
        if (result.Failure is { } failure)
        {
            throw _context.ProviderFailure(failure);
        }

        _context.Inspection = result.Inspection!;
        _context.BackupVerified = _context.Request.VerifyBackup && _context.Inspection.VerifyOnlyPassed;
        if (_context.Request.VerifyBackup && !_context.BackupVerified)
        {
            _context.Warnings.Add(new BackupWarning("backup-not-verified", "The engine's own verification of the backup did not report a result."));
        }
    }

    public async Task PlanAsync(IDatabaseRestoreProvider provider, CancellationToken cancellationToken)
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.InspectingBackup;
        RestorePlanResult result;
        try
        {
            result = await provider.PlanRestoreAsync(
                _context.Request.Connection,
                _context.Request.Credential,
                new RestorePlanRequest(_context.Request.DatabaseName, _context.Request.Mode, _context.Request.TerminateActiveConnections, _context.Inspection!),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.InternalError, RestorePipelineReasons.PlanError,
                "The restore could not be planned. Details are in the agent log.", exception);
        }

        MergePlanItems(result.Report.Items);
        _context.FailOnFailedItem(result.Report, stage);
        _context.Plan = result.Plan!;
        _context.Warnings.AddRange(_context.Plan.Warnings);
    }

    private void MergePlanItems(IEnumerable<BackupPreCheckItem> items)
    {
        foreach (var item in items)
        {
            var index = _context.PreCheck.FindIndex(existing => existing.CheckId == item.CheckId);
            if (index < 0)
            {
                _context.PreCheck.Add(item);
            }
            else if (Severity(item.Status) > Severity(_context.PreCheck[index].Status))
            {
                _context.PreCheck[index] = item;
            }
        }
    }

    private static int Severity(BackupPreCheckStatus status) => status switch
    {
        BackupPreCheckStatus.Skipped => 0,
        BackupPreCheckStatus.Passed => 1,
        BackupPreCheckStatus.Warning => 2,
        _ => 3
    };
}
