using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Agent.Core.Restore;

public sealed partial class DatabaseRestorePipeline : IDatabaseRestorePipeline
{
    private readonly IReadOnlyDictionary<DatabaseEngineId, IDatabaseRestoreProvider> _providers;
    private readonly IReadOnlyDictionary<StorageProviderId, IStorageProvider> _storages;
    private readonly IReadOnlyDictionary<DatabaseEngineId, IDatabaseBackupProvider> _discoveryProviders;
    private readonly ILogger<DatabaseRestorePipeline> _logger;
    private readonly TimeProvider _time;
    private readonly StagingUsageRegistry? _staging;

    public DatabaseRestorePipeline(
        IEnumerable<IDatabaseRestoreProvider> providers,
        IEnumerable<IStorageProvider> storages,
        ILogger<DatabaseRestorePipeline> logger,
        TimeProvider? time = null,
        StagingUsageRegistry? staging = null,
        IEnumerable<IDatabaseBackupProvider>? discoveryProviders = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(storages);
        ArgumentNullException.ThrowIfNull(logger);

        _providers = providers.ToDictionary(provider => provider.Engine);
        _storages = storages.ToDictionary(storage => storage.Id);
        _discoveryProviders = (discoveryProviders ?? []).ToDictionary(provider => provider.Engine);
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _staging = staging;
    }

    public Task<DatabaseRestorePipelineResult> RunRestoreAsync(
        DatabaseRestorePipelineRequest request,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var time = new OperationTimeProvider(_time);
        var tracker = new RestoreStageTracker(progress, time);
        _providers.TryGetValue(request.Engine, out var provider);
        var storages = request.Parts
            .Select(part => part.StorageOverride ?? (_storages.TryGetValue(part.Storage, out var storage) ? storage : null))
            .ToArray();
        return new DatabaseRestoreExecution(request, provider, storages, tracker, _logger, time, _staging).RunAsync(cancellationToken);
    }
    public async Task<DatabaseRestorePipelineResult> RunDiscoveryAsync(
        RestoreDiscoveryRequest request,
        IProgress<RestoreProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var time = new OperationTimeProvider(_time);
        var startedAt = time.GetUtcNow();
        var tracker = new RestoreStageTracker(progress, time);
        tracker.Enter(RestoreExecutionStage.Preparing);

        if (!_discoveryProviders.TryGetValue(request.Engine, out var provider))
        {
            return new DatabaseRestorePipelineResult
            {
                Status = DatabaseRestoreStatus.Failed,
                FinalStage = RestoreExecutionStage.Failed,
                Failure = new RestorePipelineFailure(RestoreAgentFailureCodes.UnsupportedCapability, RestoreExecutionStage.Preparing,
                    "unsupported-engine", "The agent does not support discovery for this database engine."),
                TargetState = DatabaseRestoreTargetState.NotModified,
                StartedAt = startedAt,
                FinishedAt = time.GetUtcNow()
            };
        }

        try
        {
            var discovery = await provider.DiscoverAsync(request.Connection, request.Credential, cancellationToken).ConfigureAwait(false);
            tracker.Enter(RestoreExecutionStage.Completed);
            return new DatabaseRestorePipelineResult
            {
                Status = DatabaseRestoreStatus.Succeeded,
                FinalStage = RestoreExecutionStage.Completed,
                TargetState = DatabaseRestoreTargetState.NotModified,
                Discovery = discovery,
                StartedAt = startedAt,
                FinishedAt = time.GetUtcNow()
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            tracker.Enter(RestoreExecutionStage.Cancelled);
            return new DatabaseRestorePipelineResult
            {
                Status = DatabaseRestoreStatus.Cancelled,
                FinalStage = RestoreExecutionStage.Cancelled,
                Failure = new RestorePipelineFailure(RestoreAgentFailureCodes.Cancelled, RestoreExecutionStage.Preparing,
                    "cancelled", "Discovery was cancelled."),
                TargetState = DatabaseRestoreTargetState.NotModified,
                StartedAt = startedAt,
                FinishedAt = time.GetUtcNow()
            };
        }
        catch (Exception exception)
        {
            LogStageFailed(_logger, exception, RestoreExecutionStage.Preparing, RestoreAgentFailureCodes.DatabaseUnavailable, exception.GetType().Name);
            tracker.Enter(RestoreExecutionStage.Failed);
            return new DatabaseRestorePipelineResult
            {
                Status = DatabaseRestoreStatus.Failed,
                FinalStage = RestoreExecutionStage.Failed,
                Failure = new RestorePipelineFailure(RestoreAgentFailureCodes.DatabaseUnavailable, RestoreExecutionStage.Preparing,
                    "discovery-failed", "Could not discover instances on the database server."),
                TargetState = DatabaseRestoreTargetState.NotModified,
                StartedAt = startedAt,
                FinishedAt = time.GetUtcNow()
            };
        }
    }

    [LoggerMessage(EventId = 200, Level = LogLevel.Warning,
        Message = "Restore stage failed: Stage={Stage} Code={Code} Reason={Reason}")]
    internal static partial void LogStageFailed(ILogger logger, Exception? exception, RestoreExecutionStage stage, string code, string reason);

    [LoggerMessage(EventId = 201, Level = LogLevel.Warning,
        Message = "Restore clean-up failed: Stage={Stage} Reason={Reason}")]
    internal static partial void LogCleanupFailed(ILogger logger, Exception? exception, RestoreExecutionStage stage, string reason);

    [LoggerMessage(EventId = 202, Level = LogLevel.Information,
        Message = "Restore finished: Status={Status} Stage={Stage} Code={Code}")]
    internal static partial void LogFinished(ILogger logger, DatabaseRestoreStatus status, RestoreExecutionStage stage, string? code);
}
