using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreApply(DatabaseRestoreContext context)
{
    private readonly DatabaseRestoreContext _context = context;

    public async Task ExecuteAsync(IDatabaseRestoreProvider provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context.Tracker.Enter(RestoreExecutionStage.PreparingTarget);

        DatabaseRestoreRequest request;
        try
        {
            var steps = _context.Parts
                .Select(part => new DatabaseRestoreStep(
                    _context.Request.Staging.ServerDirectory.Combine(part.StagedName!),
                    part.Inspection!,
                    new AgentPath(_context.Staging.FilePath(part.StagedName!))))
                .ToArray();
            request = new DatabaseRestoreRequest(
                _context.Request.DatabaseName,
                steps,
                _context.Request.Mode,
                _context.Request.TerminateActiveConnections,
                _context.Plan!,
                _context.Request.RestoreTimeout,
                _context.Request.StopAt)
            {
                Files = _context.Request.Files, Clock = _context.Time, EndOfLogAfterClockChange = _context.Request.EndOfLogAfterClockChange,
                ClockChangeMinutes = _context.Request.ClockChangeMinutes
            };
        }
        catch (ArgumentException exception)
        {
            throw _context.Fail(RestoreExecutionStage.PreparingTarget, RestoreAgentFailureCodes.InvalidConfiguration, RestorePipelineReasons.ProviderError,
                "The restore request is not valid.", exception);
        }

        _context.ExecuteStarted = true;
        try
        {
            _context.ExecuteResult = await provider.ExecuteRestoreAsync(
                _context.Request.Connection,
                _context.Request.Credential,
                request,
                new CallbackProgress<RestoreProgress>(_context.Tracker.Forward),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.Fail(_context.Tracker.Current ?? RestoreExecutionStage.Restoring, RestoreAgentFailureCodes.InternalError, RestorePipelineReasons.ProviderError,
                "The restore provider failed unexpectedly. Details are in the agent log.", exception);
        }

        _context.Warnings.AddRange(_context.ExecuteResult.Warnings);
        if (_context.ExecuteResult.Failure is { } failure)
        {
            throw _context.ProviderFailure(failure);
        }

        foreach (var outcome in _context.ExecuteResult.StepOutcomes)
        {
            if (outcome.Ordinal >= 1 && outcome.Ordinal <= _context.Parts.Count)
            {
                _context.Parts[outcome.Ordinal - 1].Outcome = outcome;
            }
        }

        _context.Tracker.Enter(RestoreExecutionStage.Finalizing);
    }

    public async Task VerifyAsync(IDatabaseRestoreProvider provider, CancellationToken cancellationToken)
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.Verifying;
        _context.Tracker.Enter(stage);
        if (provider is not IRestoreVerificationProvider verifier)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.UnsupportedCapability, RestorePipelineReasons.VerificationUnsupported,
                "This agent cannot verify restored databases of the requested engine.");
        }

        RestoreVerificationReport report;
        try
        {
            report = await verifier.VerifyDatabaseAsync(_context.Request.Connection, _context.Request.Credential,
                new RestoreVerificationRequest(_context.Request.DatabaseName, _context.Request.VerifyTimeout), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.InternalError, RestorePipelineReasons.VerificationError,
                "The restored database could not be verified. Details are in the agent log.", exception);
        }

        _context.VerificationReport = report;
        if (report.Passed)
        {
            return;
        }

        var failed = report.Checks.FirstOrDefault(check => !check.Passed);
        var reason = failed?.ReasonCode ?? RestorePipelineReasons.VerificationFailed;
        var code = reason switch
        {
            RestorePipelineReasons.Timeout => RestoreAgentFailureCodes.OperationTimedOut,
            RestoreReasonCodes.ServerCertificateUntrusted => RestoreAgentFailureCodes.ServerCertificateUntrusted,
            _ => RestoreAgentFailureCodes.VerificationFailed
        };
        throw _context.Fail(stage, code, reason, failed?.Message ?? "The restored database did not pass its verification checks.");
    }
}
