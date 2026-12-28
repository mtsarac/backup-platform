using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Backup;

internal sealed partial class DatabaseBackupExecution
{
    private readonly DatabaseBackupPipelineRequest _request;
    private readonly IDatabaseBackupProvider? _provider;
    private readonly IReadOnlyDictionary<StorageProviderId, IStorageProvider> _storages;
    private readonly IArtifactPreparer _preparer;
    private readonly BackupStageTracker _tracker;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly AgentStagingDirectory _staging;
    private readonly List<BackupWarning> _warnings = [];
    private readonly List<BackupFailure> _cleanupFailures = [];
    private readonly StagingUsageRegistry? _usage;
    private readonly List<IDisposable> _holds = [];

    private DateTimeOffset _startedAt;
    private BackupPreCheckReport? _preCheck;
    private FullBackupResult? _providerResult;
    private StagedBackupFile? _stagedFile;
    private BackupSourceFile? _sourceFile;
    private PreparedArtifact? _prepared;
    private BackupArtifactInfo? _artifact;
    private readonly List<BackupDestinationResult> _destinations = [];
    private bool _transferCancelled;
    private StagingCleanup _stagingCleanup = StagingCleanup.NotNeeded;
    private RetainedTransfer? _retained;

    public DatabaseBackupExecution(
        DatabaseBackupPipelineRequest request,
        IDatabaseBackupProvider? provider,
        IReadOnlyDictionary<StorageProviderId, IStorageProvider> storages,
        IArtifactPreparer preparer,
        BackupStageTracker tracker,
        ILogger logger,
        TimeProvider time,
        StagingUsageRegistry? usage = null)
    {
        _request = request;
        _provider = provider;
        _storages = storages;
        _preparer = preparer;
        _tracker = tracker;
        _logger = logger;
        _time = time;
        _usage = usage;
        _staging = new AgentStagingDirectory(request.Staging.AgentDirectory);
    }

    public async Task<DatabaseBackupPipelineResult> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseHolds();
        }
    }

    private async Task<DatabaseBackupPipelineResult> RunCoreAsync(CancellationToken cancellationToken)
    {
        _startedAt = _time.GetUtcNow();
        BackupFailure? failure = null;
        try
        {
            await RunStagesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TransferPausedException paused)
        {
            return Build(DatabaseBackupStatus.Paused, BackupExecutionStage.Uploading, null) with { PauseReason = paused.Reason };
        }
        catch (OperationCanceledException) when (_request.ShutdownToken.IsCancellationRequested && _artifact is not null)
        {
            return Build(DatabaseBackupStatus.Paused, BackupExecutionStage.Uploading, null) with { PauseReason = "PausedByNetworkError" };
        }
        catch (StageFailedException exception)
        {
            failure = exception.Failure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            failure = new BackupFailure(
                BackupFailureKind.Cancelled,
                _tracker.Current ?? BackupExecutionStage.Preparing,
                BackupPipelineReasons.Cancelled,
                "The backup was cancelled.");
        }
        catch (Exception exception)
        {
            var stage = _tracker.Current ?? BackupExecutionStage.Preparing;
            failure = Classify(stage, BackupPipelineReasons.Unexpected, "An unexpected error stopped the backup. Details are in the agent log.", exception);
        }

        if (failure is null)
        {
            CleanupAfterSuccess();
            _tracker.Enter(BackupExecutionStage.Completed);
            return Build(DatabaseBackupStatus.Succeeded, BackupExecutionStage.Completed, null);
        }

        var cancelled = failure.Kind == BackupFailureKind.Cancelled;
        await CleanupAfterFailureAsync(cancelled, failure).ConfigureAwait(false);
        var final = cancelled ? BackupExecutionStage.Cancelled : BackupExecutionStage.Failed;
        _tracker.Enter(final);
        return Build(cancelled ? DatabaseBackupStatus.Cancelled : DatabaseBackupStatus.Failed, final, failure);
    }

    private async Task RunStagesAsync(CancellationToken cancellationToken)
    {
        _tracker.Enter(BackupExecutionStage.Preparing);
        var (provider, targets) = ResolveProviders();

        if (_request.ResumeTransfer)
        {
            try { _retained = RetainedTransfer.Load(_staging, _request.AttemptId); }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                throw Fail(BackupExecutionStage.Preparing, BackupPipelineReasons.StagedFileMissing,
                    "The retained transfer of this attempt is no longer on this agent, so it cannot be resumed.", exception, BackupFailureKind.PreCheckFailed);
            }
            _artifact = _retained.Artifact;
            _sourceFile = _retained.SourceFile;
            _startedAt = _retained.StartedAt;
            Hold(_artifact.FileName);
            Hold(_sourceFile.FileName);
            await using var retainedStream = OpenForRead(_artifact.FileName);
            if (retainedStream.Length != _artifact.SizeBytes ||
                await ContentHasher.ComputeSha256Async(retainedStream, null, cancellationToken) != _artifact.Checksum)
                throw Fail(BackupExecutionStage.HashingArtifact, BackupPipelineReasons.StagedFileChanged, "The retained artifact no longer matches its checkpoint.");
        }
        else
        {
            await PreCheckAsync(provider, cancellationToken).ConfigureAwait(false);
            await BackUpAsync(provider, cancellationToken).ConfigureAwait(false);
            await HashSourceAsync(cancellationToken).ConfigureAwait(false);
            await PrepareArtifactAsync(cancellationToken).ConfigureAwait(false);
            await HashArtifactAsync(cancellationToken).ConfigureAwait(false);
            _retained = new RetainedTransfer(_artifact!, _sourceFile!, _providerResult?.Source, _providerResult?.Options,
                _providerResult?.Verification ?? BackupVerification.NotRun, _startedAt, _providerResult?.BackupStartedAt, _providerResult?.BackupFinishedAt,
                ChainMetadata: _providerResult?.ChainMetadata, SkippedFiles: _providerResult?.SkippedFiles);
            _retained.Save(_staging, _request.AttemptId);
        }
        if (_request.QuotaDecisionRequired)
        {
            if (_request.DecideQuotaAsync is null)
                throw Fail(BackupExecutionStage.HashingArtifact, BackupPipelineReasons.Unexpected,
                    "The first-backup size decision is unavailable; no destination was written.");
            if (!await _request.DecideQuotaAsync(_artifact!.SizeBytes, cancellationToken).ConfigureAwait(false))
                throw Fail(BackupExecutionStage.HashingArtifact, BackupPipelineReasons.QuotaExceeded,
                    "The backup does not fit the remaining storage quota; it was not uploaded and the local copy was removed.", kind: BackupFailureKind.PreCheckFailed);
        }
        else if (_request.MaxArtifactBytes is not null)
        {
            if (_request.AdjustQuotaReservationAsync is null)
                throw Fail(BackupExecutionStage.HashingArtifact, BackupPipelineReasons.Unexpected,
                    "The hard-quota reservation could not be adjusted; no destination was written.");
            if (!await _request.AdjustQuotaReservationAsync(_artifact!.SizeBytes, cancellationToken).ConfigureAwait(false))
                throw Fail(BackupExecutionStage.HashingArtifact, BackupPipelineReasons.QuotaExceeded,
                    "The backup artifact exceeds its hard-quota reservation; no destination was written.", kind: BackupFailureKind.PreCheckFailed);
        }
        await TransferAsync(targets, cancellationToken).ConfigureAwait(false);
    }

    private (IDatabaseBackupProvider Provider, (BackupPipelineDestination Destination, IStorageProvider? Storage)[] Targets) ResolveProviders()
    {
        if (_provider is null)
        {
            throw Fail(BackupExecutionStage.Preparing, BackupPipelineReasons.EngineNotAvailable,
                "No backup provider is registered for the requested database engine.");
        }

        var targets = _request.EffectiveDestinations
            .Select(destination => (destination, destination.StorageOverride ?? _storages.GetValueOrDefault(destination.Storage)))
            .ToArray();
        if (targets.Count(target => target.Item2 is not null) < Math.Max(1, _request.RequiredVerifiedReplicas))
        {
            throw Fail(BackupExecutionStage.Preparing, BackupPipelineReasons.StorageNotAvailable, targets.Length == 1
                ? "The requested storage provider is not available on this agent."
                : "Too few of the requested storage destinations are available on this agent to reach the required number of copies.",
                cause: BackupFailureCause.AgentNotConfigured);
        }

        return (_provider, targets);
    }

    private DatabaseBackupPipelineResult Build(DatabaseBackupStatus status, BackupExecutionStage finalStage, BackupFailure? failure)
    {
        DatabaseBackupPipeline.LogFinished(_logger, status, failure?.Stage ?? finalStage, failure?.ReasonCode);
        var provider = _providerResult;
        return new DatabaseBackupPipelineResult
        {
            Status = status,
            FinalStage = finalStage,
            Failure = failure,
            BackupType = _request.BackupType,
            Source = provider?.Source ?? _retained?.Source,
            StartedAt = _startedAt,
            FinishedAt = _time.GetUtcNow(),
            BackupStartedAt = provider?.BackupStartedAt ?? _retained?.BackupStartedAt,
            BackupFinishedAt = provider?.BackupFinishedAt ?? _retained?.BackupFinishedAt,
            Options = provider?.Options ?? _retained?.Options,
            PreCheck = _preCheck,
            Verification = provider?.Verification ?? _retained?.Verification ?? BackupVerification.NotRun,
            SourceFile = _sourceFile,
            Artifact = _artifact,
            Destinations = _destinations.ToArray(),
            Warnings = _warnings.ToArray(),
            ChainMetadata = provider?.ChainMetadata ?? _retained?.ChainMetadata,
            StagingCleanup = _stagingCleanup,
            CleanupFailures = _cleanupFailures.ToArray(),
            SkippedFiles = provider?.SkippedFiles ?? _retained?.SkippedFiles,
            Stages = _tracker.Records.ToArray()
        };
    }
}

internal sealed class StageFailedException(BackupFailure failure) : Exception(failure.Message)
{
    public BackupFailure Failure { get; } = failure;
}

internal sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T>
{
    public void Report(T value) => callback(value);
}
