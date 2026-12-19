using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestorePreparation(DatabaseRestoreContext context)
{
    private readonly DatabaseRestoreContext _context = context;

    public (IDatabaseRestoreProvider Provider, IStorageProvider Storage) ResolveProviders()
    {
        if (_context.Provider is null)
        {
            throw _context.Fail(RestoreExecutionStage.Preparing, RestoreAgentFailureCodes.UnsupportedCapability, RestorePipelineReasons.EngineNotAvailable,
                "This agent cannot restore databases of the requested engine.");
        }

        if (_context.Storage is null)
        {
            throw _context.FailCheck(RestoreExecutionStage.Preparing, RestoreAgentFailureCodes.ReplicaUnavailable, RestorePipelineReasons.Checks.SourceStorage,
                RestorePipelineReasons.StorageNotAvailable, "The storage that holds the replica is not available on this agent.");
        }

        if (!_context.Storage.Capabilities.Supports(StorageCapabilityIds.Read))
        {
            throw _context.FailCheck(RestoreExecutionStage.Preparing, RestoreAgentFailureCodes.UnsupportedCapability, RestorePipelineReasons.Checks.SourceStorage,
                RestorePipelineReasons.StorageNotReadable, "The storage that holds the replica cannot be read by this agent.");
        }

        _context.Pass(RestorePipelineReasons.Checks.SourceStorage, "storage-readable", "The storage that holds the replica is available and readable.");
        return (_context.Provider, _context.Storage);
    }

    public async Task PrepareAsync(IDatabaseRestoreProvider provider, IStorageProvider storage, CancellationToken cancellationToken)
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.Preparing;
        ValidateKey(stage);
        InspectStagingDirectory(stage);
        await CheckReplicaAsync(storage, stage, cancellationToken).ConfigureAwait(false);

        BackupPreCheckReport report;
        try
        {
            report = await provider.PreCheckRestoreAsync(
                _context.Request.Connection,
                _context.Request.Credential,
                new RestorePreCheckRequest(_context.Request.DatabaseName, _context.Request.Mode, _context.Request.TerminateActiveConnections, _context.Request.ExpectedSizeBytes),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.InternalError, RestorePipelineReasons.PreCheckError,
                "The restore pre-check could not be completed. Details are in the agent log.", exception);
        }

        _context.PreCheck.AddRange(report.Items);
        _context.FailOnFailedItem(report, stage);
    }

    private void ValidateKey(RestoreExecutionStage stage)
    {
        if (!ManagedBackupLayout.TryParseStorageKey(_context.Request.StorageKey.Value, out var parsed) || parsed is null || parsed.IsPartial)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.InvalidConfiguration, RestorePipelineReasons.Checks.SourceKey,
                RestorePipelineReasons.InvalidReplicaKey, "The replica's storage key is not a key of the platform's own layout.");
        }

        if (parsed.TenantId != _context.Request.TenantId)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.InvalidConfiguration, RestorePipelineReasons.Checks.SourceKey,
                RestorePipelineReasons.ReplicaTenantMismatch, "The replica does not belong to the tenant of this restore.");
        }

        _context.Pass(RestorePipelineReasons.Checks.SourceKey, "replica-key-valid", "The replica's storage key belongs to this tenant.");
    }

    private void InspectStagingDirectory(RestoreExecutionStage stage)
    {
        var access = _context.Staging.Inspect();
        if (!access.DirectoryExists)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.StagingInvalid, BackupPreCheckIds.StagingAgentAccess,
                RestorePipelineReasons.StagingMissing, "The staging directory does not exist on the agent.", BackupFailureCause.StagingInvalid);
        }

        if (!access.CanWrite)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.StagingInvalid, BackupPreCheckIds.StagingAgentAccess,
                RestorePipelineReasons.StagingNotWritable, "The agent cannot write to the staging directory.", BackupFailureCause.StagingInvalid);
        }

        _context.Pass(BackupPreCheckIds.StagingAgentAccess, "staging-writable", "The agent can write to the staging directory.");

        if (access.FreeBytes is not { } free)
        {
            _context.Warn(BackupPreCheckIds.StagingDiskSpace, RestorePipelineReasons.StagingSpaceUnknown,
                "The free space of the staging volume could not be determined.");
        }
        else if (free < _context.Request.ExpectedSizeBytes * (_context.Request.Decryption is null ? 1 : 2))
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.InsufficientDiskSpace, BackupPreCheckIds.StagingDiskSpace,
                RestorePipelineReasons.StagingInsufficientSpace, "The staging volume does not have enough free space for the backup file.",
                BackupFailureCause.StagingInvalid);
        }
        else
        {
            _context.Pass(BackupPreCheckIds.StagingDiskSpace, "staging-space-sufficient", "The staging volume has enough free space for the backup file.");
        }
    }

    private async Task CheckReplicaAsync(IStorageProvider storage, RestoreExecutionStage stage, CancellationToken cancellationToken)
    {
        StorageObjectMetadata? metadata;
        try
        {
            metadata = await storage.GetMetadataAsync(_context.Request.StorageKey, cancellationToken).ConfigureAwait(false);
        }
        catch (StorageException exception)
        {
            throw _context.StorageFailure(stage, exception, RestorePipelineReasons.Checks.SourceReplica);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.StorageUnavailable, RestorePipelineReasons.Checks.SourceReplica,
                RestorePipelineReasons.ReplicaReadFailed, "The storage failed unexpectedly. Details are in the agent log.",
                BackupFailureCause.StorageUnavailable, exception);
        }

        if (metadata is null)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.ReplicaUnavailable, RestorePipelineReasons.Checks.SourceReplica,
                RestorePipelineReasons.ReplicaMissing, "The replica no longer exists in storage.");
        }

        if (metadata.SizeBytes != _context.Request.ExpectedSizeBytes)
        {
            throw _context.FailCheck(stage, RestoreAgentFailureCodes.ChecksumMismatch, RestorePipelineReasons.Checks.SourceReplica,
                RestorePipelineReasons.ReplicaSizeMismatch, "The stored replica has a different size than when it was published, so it cannot be trusted.");
        }

        _context.Pass(RestorePipelineReasons.Checks.SourceReplica, "replica-present", "The replica exists and has the recorded size.");
    }
}
