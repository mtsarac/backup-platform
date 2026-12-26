using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreInspection(DatabaseRestoreContext context)
{
    private readonly DatabaseRestoreContext _context = context;

    public async Task InspectAsync(IDatabaseRestoreProvider provider, CancellationToken cancellationToken)
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.InspectingBackup;
        _context.Tracker.Enter(stage);
        var part = _context.Current;

        RestoreInspectionResult result;
        try
        {
            result = await provider.InspectBackupAsync(
                _context.Request.Connection,
                _context.Request.Credential,
                new RestoreInspectionRequest(_context.Request.Staging.ServerDirectory.Combine(part.StagedName!), _context.Request.VerifyBackup, _context.Request.VerifyTimeout,
                    new AgentPath(_context.Staging.FilePath(part.StagedName!))) { Clock = _context.Time },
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

        part.Inspection = result.Inspection!;
        part.BackupVerified = _context.Request.VerifyBackup && part.Inspection.VerifyOnlyPassed;
        if (_context.Request.VerifyBackup && !part.BackupVerified)
        {
            _context.Warnings.Add(new BackupWarning("backup-not-verified", "The engine's own verification of the backup did not report a result."));
        }

        CheckLayoutAgainstAnchor(part);
        CheckDeclaredType(part);
    }

    private void CheckDeclaredType(DatabaseRestorePartRun part)
    {
        var declared = part.Part.BackupType switch
        {
            "Full" => RestoreBackupKind.Database,
            "Differential" => RestoreBackupKind.Differential,
            "TransactionLog" => RestoreBackupKind.TransactionLog,
            _ => (RestoreBackupKind?)null
        };
        if (declared is null || declared != part.Inspection!.Header.Kind)
        {
            throw _context.Fail(RestoreExecutionStage.InspectingBackup, RestoreAgentFailureCodes.BackupTypeUnsupported,
                RestorePipelineReasons.BackupTypeUnsupported,
                "The backup in this part is not the type the restore plan ordered, so the parts cannot be applied in order.");
        }
    }

    private void CheckLayoutAgainstAnchor(DatabaseRestorePartRun part)
    {
        if (part.Ordinal == 1)
        {
            if (part.Inspection!.Header.Kind != RestoreBackupKind.Database)
            {
                throw _context.Fail(RestoreExecutionStage.InspectingBackup, RestoreAgentFailureCodes.BackupTypeUnsupported,
                    RestorePipelineReasons.BackupTypeUnsupported, "A restore starts with a full database backup.");
            }

            return;
        }

        var anchor = _context.Parts[0].Inspection!;
        var anchorFiles = anchor.Files.Select(file => (file.LogicalName, file.Kind)).OrderBy(file => file.LogicalName, StringComparer.OrdinalIgnoreCase).ToArray();
        var partFiles = part.Inspection!.Files.Select(file => (file.LogicalName, file.Kind)).OrderBy(file => file.LogicalName, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!anchorFiles.SequenceEqual(partFiles))
        {
            throw _context.Fail(RestoreExecutionStage.InspectingBackup, RestoreAgentFailureCodes.UnsupportedLayout,
                RestorePipelineReasons.UnsupportedLayout,
                "A later backup in this chain has a different file layout than the full backup, so it cannot be restored onto the same database.");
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
                new RestorePlanRequest(_context.Request.DatabaseName, _context.Request.Mode, _context.Request.TerminateActiveConnections, _context.Parts[0].Inspection!, _context.Request.Files),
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
