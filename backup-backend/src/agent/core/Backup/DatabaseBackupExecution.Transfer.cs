using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.Transfer;

namespace BackupPlatform.Agent.Core.Backup;

internal sealed partial class DatabaseBackupExecution
{
    private async Task TransferAsync((BackupPipelineDestination Destination, IStorageProvider? Storage)[] targets, CancellationToken cancellationToken)
    {
        foreach (var (destination, storage) in targets)
        {
            if (_request.PauseToken.IsCancellationRequested) throw new TransferPausedException("Operator");
            if (!_request.ResumeTransfer && _request.RecordCheckpointAsync is { } record && destination.ConnectionId is { } destinationId)
                await record(new TransferCheckpointContract { StorageProvider = destination.Storage.Value, DestinationId = destinationId }, cancellationToken).ConfigureAwait(false);
            if (_request.TimeRulePauseToken.IsCancellationRequested) throw new TransferPausedException("TimeRule");
            if (_transferCancelled || cancellationToken.IsCancellationRequested)
            {
                _transferCancelled = true;
                var now = _time.GetUtcNow();
                _destinations.Add(new BackupDestinationResult(destination, BackupDestinationState.Cancelled, null,
                    new BackupFailure(BackupFailureKind.Cancelled, BackupExecutionStage.Uploading, BackupPipelineReasons.Cancelled, "The backup was cancelled."),
                    false, null, false, now, now));
                continue;
            }

            _destinations.Add(await TransferOneAsync(destination, storage, cancellationToken).ConfigureAwait(false));
        }

        if (_destinations.Any(result => result.State == BackupDestinationState.Verified))
        {
            if (_request.ReplicationPolicySatisfied is { } policy && !policy(_destinations))
                throw Fail(BackupExecutionStage.VerifyingReplica, BackupPipelineReasons.StorageNotAvailable,
                    "The verified replicas do not satisfy the admitted 3-2-1 policy.", kind: BackupFailureKind.StorageWriteFailed,
                    cause: BackupFailureCause.StorageUnavailable);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new StageFailedException(_destinations.Select(result => result.Failure).First(failure => failure is not null)!);
    }

    private async Task<BackupDestinationResult> TransferOneAsync(BackupPipelineDestination destination, IStorageProvider? storage, CancellationToken cancellationToken)
    {
        var startedAt = _time.GetUtcNow();
        var transfer = new Transfer();
        BackupFailure? failure = null;
        BackupReplicaInfo? replica = null;
        var cancelled = false;
        using var deadline = new CancellationTokenSource(_request.DestinationTimeout ?? DatabaseBackupPipelineRequest.DefaultDestinationTimeout, _time);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _request.PauseToken, _request.TimeRulePauseToken, deadline.Token);
        try
        {
            if (storage is null)
            {
                throw Fail(BackupExecutionStage.Uploading, BackupPipelineReasons.StorageNotAvailable,
                    "The requested storage provider is not available on this agent.", kind: BackupFailureKind.StorageWriteFailed, cause: BackupFailureCause.Unsupported);
            }

            await UploadAsync(destination, storage, transfer, deadline, bounded.Token).ConfigureAwait(false);
            replica = await VerifyReplicaAsync(storage, transfer, bounded.Token).ConfigureAwait(false);
        }
        catch (TransferPausedException) { throw; }
        catch (OperationCanceledException) when (_request.PauseToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TransferPausedException("Operator");
        }
        catch (OperationCanceledException) when (_request.TimeRulePauseToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TransferPausedException("TimeRule");
        }
        catch (StageFailedException exception)
        {
            failure = exception.Failure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            _transferCancelled = true;
            failure = new BackupFailure(BackupFailureKind.Cancelled, _tracker.Current ?? BackupExecutionStage.Uploading, BackupPipelineReasons.Cancelled, "The backup was cancelled.");
        }
        catch (OperationCanceledException exception)
        {
            failure = Classify(_tracker.Current ?? BackupExecutionStage.Uploading, BackupPipelineReasons.DestinationTimeout,
                "The storage destination did not finish within the allowed time.", exception, null, BackupFailureCause.Timeout);
        }
        catch (Exception exception)
        {
            failure = Classify(_tracker.Current ?? BackupExecutionStage.Uploading, BackupPipelineReasons.Unexpected,
                "An unexpected error stopped a storage destination. Details are in the agent log.", exception);
        }

        var objectMayRemain = false;
        if (replica is null && transfer.Stored && storage is not null && transfer.Key is not null)
        {
            objectMayRemain = !await RemoveUnverifiedReplicaAsync(storage, transfer.Key).ConfigureAwait(false);
        }
        if (replica is not null || storage is null || transfer.Key is null || transfer.ProviderState is not { } abandoned
            || await AbortAbandonedUploadAsync(storage, transfer.Key, abandoned).ConfigureAwait(false))
            ForgetUpload(destination);

        return new BackupDestinationResult(
            destination,
            replica is not null ? BackupDestinationState.Verified : cancelled ? BackupDestinationState.Cancelled : BackupDestinationState.Failed,
            replica, failure, transfer.Stored, transfer.Key, objectMayRemain, startedAt, _time.GetUtcNow());
    }

    private async Task<bool> AbortAbandonedUploadAsync(IStorageProvider storage, StorageObjectKey key, string providerState)
    {
        try
        {
            using var bounded = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await storage.AbortTransferAsync(key, providerState, bounded.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            RecordCleanupFailure(BackupExecutionStage.Uploading, BackupPipelineReasons.ReplicaCleanupFailed,
                "An abandoned upload could not be aborted and its uploaded parts may still be present in the storage.", exception);
            return false;
        }
    }

    private void JournalUpload(BackupPipelineDestination destination, StorageObjectKey? key, string providerState)
    {
        if (_retained is null || destination.ConnectionId is not { } destinationId || key is null) return;
        _retained = _retained.With(new RetainedUpload(destination.Storage.Value, destinationId, key.Value, providerState));
        _retained.Save(_staging, _request.AttemptId);
    }

    private void ForgetUpload(BackupPipelineDestination destination)
    {
        if (_retained is null || destination.ConnectionId is not { } destinationId) return;
        _retained = _retained.Without(destination.Storage.Value, destinationId);
        try { _retained.Save(_staging, _request.AttemptId); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
    private async Task UploadAsync(BackupPipelineDestination destination, IStorageProvider storage, Transfer transfer, CancellationTokenSource destinationDeadline, CancellationToken cancellationToken)
    {
        const BackupExecutionStage stage = BackupExecutionStage.Uploading;
        _tracker.Enter(stage);
        var artifact = _artifact!;

        try
        {
            transfer.Key = _request.StoragePrefix.Combine(artifact.FileName);
        }
        catch (ArgumentException exception)
        {
            throw Fail(stage, BackupPipelineReasons.StorageInvalidKey,
                "The artifact name cannot be used as a storage key.", exception, BackupFailureKind.StorageWriteFailed);
        }

        FileStream stream;
        try
        {
            stream = OpenForRead(artifact.FileName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Fail(stage, BackupPipelineReasons.ArtifactFileUnreadable,
                "The artifact file could not be read for upload.", exception, BackupFailureKind.StorageWriteFailed);
        }

        await using (stream.ConfigureAwait(false))
        {
            if (stream.Length != artifact.SizeBytes)
            {
                throw Fail(stage, BackupPipelineReasons.StagedFileChanged,
                    "The staged artifact changed after it was hashed, so it cannot be uploaded.", kind: BackupFailureKind.StorageWriteFailed);
            }

            IUploadBandwidthSession? pacing;
            try
            {
                pacing = _request.UploadBandwidth is { } bandwidth ? await bandwidth.BeginAsync(storage.Topology, cancellationToken).ConfigureAwait(false) : null;
            }
            catch (UploadPolicyException exception)
            {
                throw Fail(stage, BackupPipelineReasons.UploadPolicyUnavailable, "The upload limits could not be obtained, so the upload was not started.",
                    exception, BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageUnavailable);
            }

            StorageObjectMetadata? stored = null;
            await using var pacingScope = pacing;
            using var pauseRegistration = pacing?.TimeRulePauseToken.Register(() => destinationDeadline.Cancel());
            try
            {
                if (pacing is not null)
                {
                    destinationDeadline.CancelAfter((_request.DestinationTimeout ?? DatabaseBackupPipelineRequest.DefaultDestinationTimeout) + pacing.DeadlineAllowance(artifact.SizeBytes));
                }
                var progress = new CallbackProgress<long>(bytes => _tracker.Report(
                    stage, artifact.SizeBytes > 0 ? bytes * 100.0 / artifact.SizeBytes : 100, bytes, artifact.SizeBytes));
                var prior = _request.Checkpoints.SingleOrDefault(x => x.StorageProvider == destination.Storage.Value && x.DestinationId == destination.ConnectionId);
                var checkpoint = prior is null ? null : new StorageTransferCheckpoint(prior.VerifiedByteOffset, prior.ProviderState);
                transfer.ProviderState = prior?.ProviderState;
                var options = new StoragePutOptions(_request.Overwrite, artifact.Checksum, artifact.SizeBytes)
                {
                    RecordCheckpointAsync = async (next, token) =>
                    {
                        transfer.ProviderState = next.ProviderState;
                        if (next.ProviderState is { } state) JournalUpload(destination, transfer.Key, state);
                        if (_request.RecordCheckpointAsync is { } record && destination.ConnectionId is { } destinationId)
                            await record(new TransferCheckpointContract { StorageProvider = destination.Storage.Value, DestinationId = destinationId,
                                VerifiedByteOffset = next.VerifiedByteOffset, ProviderState = next.ProviderState }, token).ConfigureAwait(false);
                        checkpoint = next;
                    }
                };
                for (var retry = 0; ; retry++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stream.Position = 0;
                    using var stall = new CancellationTokenSource(_request.UploadStallTimeout, _time);
                    using var guarded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stall.Token);
                    void Touch() => stall.CancelAfter(_request.UploadStallTimeout);
                    try
                    {
                        try
                        {
                            stored = await storage.PutAsync(transfer.Key, new ReadObservedStream(pacing?.Wrap(stream) ?? stream, Touch), options with { Checkpoint = checkpoint },
                                new CallbackProgress<long>(bytes => { Touch(); progress.Report(bytes); }), guarded.Token).ConfigureAwait(false);
                        }
                        catch (StorageException error) when (error.Kind == StorageFailureKind.AlreadyExists && retry > 0 && !_request.ResumeTransfer)
                        {
                            var found = await storage.VerifyAsync(transfer.Key, new StorageVerificationExpectation(artifact.SizeBytes, artifact.Checksum), cancellationToken).ConfigureAwait(false);
                            if (found.Status != StorageVerificationStatus.Verified) throw;
                        }
                        break;
                    }
                    catch (Exception error) when (error is OperationCanceledException or StorageException && stall.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                    {
                        throw new TransferPausedException("PausedByNetworkError");
                    }
                    catch (StorageException error) when (error.Kind is StorageFailureKind.NetworkUnavailable or StorageFailureKind.Timeout)
                    {
                        if (retry == 3) throw new TransferPausedException("PausedByNetworkError");
                        await Task.Delay(TimeSpan.FromSeconds(1 << retry), _time, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (pacing?.TimeRulePauseToken.IsCancellationRequested == true
                && !_request.PauseToken.IsCancellationRequested && !_request.TimeRulePauseToken.IsCancellationRequested)
            {
                throw new TransferPausedException("TimeRule");
            }
            catch (StorageException exception) when (exception.Kind == StorageFailureKind.AlreadyExists && _request.ResumeTransfer)
            {
            }
            catch (StorageException exception)
            {
                if (exception is { ObjectMayRemain: true, RemainingObjectKey: { } remaining })
                {
                    transfer.Stored = true;
                    transfer.Key = remaining;
                }
                throw Fail(stage, StorageReason(exception.Kind), exception.Message, exception, BackupFailureKind.StorageWriteFailed, StorageCause(exception.Kind));
            }
            catch (OperationCanceledException exception) when (exception.Data[nameof(StorageException)] is StorageException { ObjectMayRemain: true, RemainingObjectKey: { } })
            {
                transfer.Stored = true;
                transfer.Key = ((StorageException)exception.Data[nameof(StorageException)]!).RemainingObjectKey;
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not StageFailedException and not TransferPausedException)
            {
                throw Fail(stage, BackupPipelineReasons.StorageUnexpected,
                    "The storage provider failed unexpectedly. Details are in the agent log.", exception, BackupFailureKind.StorageWriteFailed,
                    BackupFailureCause.StorageUnavailable);
            }

            transfer.Stored = true;
            if (stored is not null && (stored.SizeBytes != artifact.SizeBytes || (stored.Checksum is { } checksum && checksum != artifact.Checksum)))
            {
                throw Fail(stage, BackupPipelineReasons.StorageIntegrityMismatch,
                    "The storage reported a different size or checksum than the artifact that was sent.", kind: BackupFailureKind.StorageWriteFailed,
                    cause: BackupFailureCause.StorageUnavailable);
            }
        }
    }

    private async Task<BackupReplicaInfo> VerifyReplicaAsync(IStorageProvider storage, Transfer transfer, CancellationToken cancellationToken)
    {
        const BackupExecutionStage stage = BackupExecutionStage.VerifyingReplica;
        _tracker.Enter(stage);
        var artifact = _artifact!;
        StorageVerificationResult verification;
        try
        {
            for (var retry = 0; ; retry++)
            {
                try
                {
                    verification = await storage.VerifyAsync(transfer.Key!, new StorageVerificationExpectation(artifact.SizeBytes, artifact.Checksum), cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (StorageException error) when (error.Kind is StorageFailureKind.NetworkUnavailable or StorageFailureKind.Timeout)
                {
                    if (retry == 3) throw new TransferPausedException("PausedByNetworkError");
                    await Task.Delay(TimeSpan.FromSeconds(1 << retry), _time, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not StageFailedException and not TransferPausedException)
        {
            var message = exception is StorageException storageException
                ? storageException.Message
                : "The stored copy could not be verified. Details are in the agent log.";
            throw Fail(stage, BackupPipelineReasons.ReplicaVerificationError, message, exception, BackupFailureKind.ReplicaVerificationFailed);
        }

        var (reason, text) = verification.Status switch
        {
            StorageVerificationStatus.Verified => (null, null),
            StorageVerificationStatus.Missing => (BackupPipelineReasons.ReplicaMissing, "The stored copy is missing after the upload."),
            StorageVerificationStatus.SizeMismatch => (BackupPipelineReasons.ReplicaSizeMismatch, "The stored copy has a different size than the artifact."),
            StorageVerificationStatus.ChecksumMismatch => (BackupPipelineReasons.ReplicaChecksumMismatch, "The stored copy has a different checksum than the artifact."),
            _ => (BackupPipelineReasons.ReplicaInconclusive, "The storage could not confirm the size and checksum of the stored copy.")
        };

        if (reason is not null)
        {
            throw Fail(stage, reason, text!, kind: BackupFailureKind.ReplicaVerificationFailed);
        }

        return new BackupReplicaInfo(
            verification.Location,
            verification.ActualSizeBytes ?? artifact.SizeBytes,
            verification.ActualChecksum ?? artifact.Checksum,
            verification.Status,
            verification.Method,
            _time.GetUtcNow());
    }

    private sealed class Transfer
    {
        public StorageObjectKey? Key { get; set; }
        public bool Stored { get; set; }
        public string? ProviderState { get; set; }
    }
    private async Task<bool> RemoveUnverifiedReplicaAsync(IStorageProvider storage, StorageObjectKey key)
    {
        var stage = _tracker.Current ?? BackupExecutionStage.Uploading;
        if (!storage.Capabilities.Supports(StorageCapabilityIds.Delete))
        {
            RecordCleanupFailure(stage, BackupPipelineReasons.ReplicaCleanupFailed,
                "A stored copy that could not be verified remains because the storage cannot delete.", null);
            return false;
        }

        try
        {
            using var bounded = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await storage.DeleteAsync(key, bounded.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            RecordCleanupFailure(stage, BackupPipelineReasons.ReplicaCleanupFailed,
                "A stored copy that could not be verified could not be removed and may still be present.", exception);
            return false;
        }
    }
}
