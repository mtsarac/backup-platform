using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreExecution
{
    private readonly DatabaseRestoreContext _context;
    private readonly DatabaseRestorePreparation _preparation;
    private readonly DatabaseRestoreArtifactTransfer _transfer;
    private readonly DatabaseRestoreInspection _inspection;
    private readonly DatabaseRestoreApply _apply;
    private readonly DatabaseRestoreFinalization _finalization;

    public DatabaseRestoreExecution(
        DatabaseRestorePipelineRequest request,
        IDatabaseRestoreProvider? provider,
        IReadOnlyList<IStorageProvider?> storages,
        RestoreStageTracker tracker,
        ILogger logger,
        TimeProvider time,
        StagingUsageRegistry? usage = null)
    {
        _context = new DatabaseRestoreContext(request, provider, storages, tracker, logger, time, usage);
        _preparation = new DatabaseRestorePreparation(_context);
        _transfer = new DatabaseRestoreArtifactTransfer(_context);
        _inspection = new DatabaseRestoreInspection(_context);
        _apply = new DatabaseRestoreApply(_context);
        _finalization = new DatabaseRestoreFinalization(_context);
    }

    public async Task<DatabaseRestorePipelineResult> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var hold in _context.Holds)
            {
                hold.Dispose();
            }

            _context.Holds.Clear();
        }
    }

    private async Task<DatabaseRestorePipelineResult> RunCoreAsync(CancellationToken cancellationToken)
    {
        _context.StartedAt = _context.Time.GetUtcNow();
        RestorePipelineFailure? failure = null;
        try
        {
            await RunStagesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RestoreStageFailedException exception)
        {
            failure = exception.Failure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            failure = new RestorePipelineFailure(
                RestoreAgentFailureCodes.Cancelled,
                _context.Tracker.Current ?? RestoreExecutionStage.Preparing,
                RestorePipelineReasons.Cancelled,
                "The restore was cancelled.");
        }
        catch (Exception exception)
        {
            failure = _context.Classify(
                _context.Tracker.Current ?? RestoreExecutionStage.Preparing,
                RestoreAgentFailureCodes.InternalError,
                RestorePipelineReasons.Unexpected,
                "An unexpected error stopped the restore. Details are in the agent log.",
                exception);
        }

        await _finalization.CleanUpVerificationDatabaseAsync().ConfigureAwait(false);

        _finalization.CleanUpStagedCopy();

        if (failure is null)
        {
            _context.Tracker.Enter(RestoreExecutionStage.Completed);
            return Build(DatabaseRestoreStatus.Succeeded, RestoreExecutionStage.Completed, null);
        }

        var cancelled = failure.Code == RestoreAgentFailureCodes.Cancelled;
        var final = cancelled ? RestoreExecutionStage.Cancelled : RestoreExecutionStage.Failed;
        _context.Tracker.Enter(final);
        return Build(cancelled ? DatabaseRestoreStatus.Cancelled : DatabaseRestoreStatus.Failed, final, failure);
    }

    private async Task RunStagesAsync(CancellationToken cancellationToken)
    {
        _context.Tracker.Enter(RestoreExecutionStage.Preparing);

        var provider = _preparation.ResolveProvider();

        cancellationToken.ThrowIfCancellationRequested();
        await _preparation.PrepareAsync(provider, cancellationToken).ConfigureAwait(false);

        foreach (var part in _context.Parts)
        {
            _context.Advance();
            cancellationToken.ThrowIfCancellationRequested();
            await _transfer.DownloadAsync(_context.Storages[part.Ordinal - 1]!, cancellationToken).ConfigureAwait(false);
        }

        _context.Reset();
        foreach (var part in _context.Parts)
        {
            _context.Advance();
            cancellationToken.ThrowIfCancellationRequested();
            _transfer.VerifyChecksum();
            cancellationToken.ThrowIfCancellationRequested();
            await _transfer.DecryptAsync(cancellationToken).ConfigureAwait(false);
        }

        _context.Reset();
        foreach (var part in _context.Parts)
        {
            _context.Advance();
            cancellationToken.ThrowIfCancellationRequested();
            await _inspection.InspectAsync(provider, cancellationToken).ConfigureAwait(false);
        }

        _context.Reset();
        cancellationToken.ThrowIfCancellationRequested();
        await _inspection.PlanAsync(provider, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (_context.Request.Purpose == RestorePipelinePurpose.Precheck)
        {
            return;
        }

        await _apply.ExecuteAsync(provider, cancellationToken).ConfigureAwait(false);
        if (_context.Request.Purpose == RestorePipelinePurpose.Verification)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _apply.VerifyAsync(provider, cancellationToken).ConfigureAwait(false);
        }
    }

    private DatabaseRestorePipelineResult Build(DatabaseRestoreStatus status, RestoreExecutionStage finalStage, RestorePipelineFailure? failure)
    {
        DatabaseRestorePipeline.LogFinished(_context.Logger, status, failure?.Stage ?? finalStage, failure?.Code);
        var executed = _context.ExecuteResult;
        return new DatabaseRestorePipelineResult
        {
            Status = status,
            FinalStage = finalStage,
            Failure = failure,
            TargetState = _context.Request.Purpose == RestorePipelinePurpose.Verification
                ? DatabaseRestoreTargetState.NotModified
                : executed?.TargetState ?? (_context.ExecuteStarted ? DatabaseRestoreTargetState.Unknown : DatabaseRestoreTargetState.NotModified),
            DatabaseState = executed?.DatabaseState,
            StartedAt = _context.StartedAt,
            FinishedAt = _context.Time.GetUtcNow(),
            RestoreStartedAt = executed?.RestoreStartedAt,
            RestoreFinishedAt = executed?.RestoreFinishedAt,
            PreCheck = _context.PreCheck.ToArray(),
            Inspection = _context.Inspection,
            Plan = _context.Plan,
            FileMappings = executed is { FileMappings.Count: > 0 } ? executed.FileMappings : _context.Plan?.Mappings ?? [],
            Warnings = _context.Warnings.ToArray(),
            ChecksumVerified = _context.ChecksumVerified,
            BackupVerified = _context.BackupVerified,
            StagingCleanup = _context.StagingCleanup,
            Stages = _context.Tracker.Records.ToArray(),
            Verification = _context.Request.Purpose == RestorePipelinePurpose.Verification
                ? new RestoreVerificationOutcome(_context.VerificationReport, _context.VerificationCleanup, _context.VerificationCleanupReason)
                : null,
            RetainedDatabaseName = executed?.RetainedDatabaseName,
            StepOutcomes = executed?.StepOutcomes ?? []
        };
    }

    internal static bool IsDiskFull(Exception exception) =>
        exception is IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) or 28 or 122 };
}

internal sealed class RestoreStageFailedException(RestorePipelineFailure failure) : Exception(failure.Message)
{
    public RestorePipelineFailure Failure { get; } = failure;
}
