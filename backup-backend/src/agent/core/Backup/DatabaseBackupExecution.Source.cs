using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Backup;

internal sealed partial class DatabaseBackupExecution
{
    private async Task PreCheckAsync(IDatabaseBackupProvider provider, CancellationToken cancellationToken)
    {
        const BackupExecutionStage stage = BackupExecutionStage.Preparing;
        try
        {
            _preCheck = await provider.PreCheckFullBackupAsync(
                _request.Connection,
                _request.Credential,
                new FullBackupPreCheckRequest(_request.DatabaseName, staging: _request.Staging) { Files = _request.Options.Files, BackupType = _request.BackupType },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not StageFailedException)
        {
            throw Fail(stage, BackupPipelineReasons.PreCheckError, "The backup pre-check could not be completed. Details are in the agent log.", exception);
        }

        foreach (var item in _preCheck.Items.Where(item => item.Status == BackupPreCheckStatus.Warning))
        {
            _warnings.Add(new BackupWarning($"precheck.{item.CheckId}.{item.ReasonCode}", item.Message));
        }

        if (!_preCheck.CanProceed)
        {
            var first = _preCheck.Items.First(item => item.Status == BackupPreCheckStatus.Failed);
            throw new StageFailedException(Classify(stage, first.ReasonCode, first.Message, null, BackupFailureKind.PreCheckFailed, first.Cause) with
            {
                StagingNeededBytes = first.StagingNeededBytes,
                StagingAvailableBytes = first.StagingAvailableBytes,
                FailureDetail = first.FailureDetail
            });
        }
    }

    private async Task BackUpAsync(IDatabaseBackupProvider provider, CancellationToken cancellationToken)
    {
        FullBackupRequest backupRequest;
        FullBackupResult result;
        try
        {
            var stagedFileName = ManagedBackupLayout.StagedFileName(_request.DatabaseName, _startedAt, Guid.NewGuid());
            Hold(stagedFileName);
            backupRequest = new FullBackupRequest(
                _request.DatabaseName,
                _request.Staging,
                stagedFileName,
                _request.Options,
                _request.BackupTimeout,
                _request.VerifyTimeout,
                _request.StagingOnFailure,
                _request.BackupType) { Clock = _time };
            result = await provider.ExecuteFullBackupAsync(
                _request.Connection,
                _request.Credential,
                backupRequest,
                new CallbackProgress<BackupProgress>(_tracker.Forward),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not StageFailedException)
        {
            throw Fail(BackupExecutionStage.BackingUp, BackupPipelineReasons.ProviderError, "The backup provider failed unexpectedly. Details are in the agent log.", exception);
        }

        _providerResult = result;
        _warnings.AddRange(result.Warnings);
        if (result.Status != FullBackupStatus.Succeeded)
        {
            _stagingCleanup = result.Cleanup;
            throw new StageFailedException(result.Failure!);
        }

        _stagedFile = result.StagedFile;
    }

    private async Task HashSourceAsync(CancellationToken cancellationToken)
    {
        const BackupExecutionStage stage = BackupExecutionStage.HashingSource;
        _tracker.Enter(stage);
        var staged = _stagedFile!;
        var (checksum, size) = await HashFileAsync(
            staged.FileName, stage, BackupPipelineReasons.StagedFileMissing, BackupPipelineReasons.SourceHashFailed,
            BackupFailureKind.SourceHashFailed, cancellationToken).ConfigureAwait(false);
        if (size != staged.SizeBytes)
        {
            throw Fail(stage, BackupPipelineReasons.StagedFileChanged,
                "The staged backup file changed after it was verified, so it cannot be trusted.", kind: BackupFailureKind.SourceHashFailed);
        }

        _sourceFile = new BackupSourceFile(staged.FileName, size, checksum);
    }

    private async Task PrepareArtifactAsync(CancellationToken cancellationToken)
    {
        const BackupExecutionStage stage = BackupExecutionStage.PreparingArtifact;
        _tracker.Enter(stage);
        try
        {
            _prepared = await _preparer.PrepareAsync(
                new ArtifactPreparationInput(_staging, _sourceFile!.FileName, _request.BackupType, _providerResult!.Options!.Applied, _request.Encryption),
                cancellationToken).ConfigureAwait(false);
            Hold(_prepared.FileName);
            if (!_staging.FileExists(_prepared.FileName))
            {
                throw Fail(stage, BackupPipelineReasons.ArtifactFileMissing,
                    "Artifact preparation did not leave a file in the staging directory.", kind: BackupFailureKind.ArtifactPreparationFailed);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not StageFailedException)
        {
            throw Fail(stage, BackupPipelineReasons.ArtifactPreparationFailed,
                "The backup artifact could not be prepared. Details are in the agent log.", exception, BackupFailureKind.ArtifactPreparationFailed);
        }
    }

    private async Task HashArtifactAsync(CancellationToken cancellationToken)
    {
        const BackupExecutionStage stage = BackupExecutionStage.HashingArtifact;
        _tracker.Enter(stage);
        var prepared = _prepared!;
        var (checksum, size) = await HashFileAsync(
            prepared.FileName, stage, BackupPipelineReasons.ArtifactFileMissing, BackupPipelineReasons.ArtifactHashFailed,
            BackupFailureKind.ArtifactPreparationFailed, cancellationToken).ConfigureAwait(false);
        _artifact = new BackupArtifactInfo(prepared.FileName, size, checksum, prepared.IsSourceFile, prepared.Transforms, prepared.Seal);
    }
    private async Task<(ContentChecksum Checksum, long Size)> HashFileAsync(
        string fileName,
        BackupExecutionStage stage,
        string missingReason,
        string failedReason,
        BackupFailureKind kind,
        CancellationToken cancellationToken)
    {
        FileStream stream;
        try
        {
            stream = OpenForRead(fileName);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw Fail(stage, missingReason, "The staged file is missing.", exception, kind);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Fail(stage, failedReason, "The staged file could not be read. Check the agent's access to the staging directory.", exception, kind);
        }

        await using (stream.ConfigureAwait(false))
        {
            var length = stream.Length;
            long read = 0;
            try
            {
                var checksum = await ContentHasher.ComputeSha256Async(
                    stream,
                    new CallbackProgress<long>(bytes =>
                    {
                        read = bytes;
                        _tracker.Report(stage, length > 0 ? bytes * 100.0 / length : 100, bytes, length);
                    }),
                    cancellationToken).ConfigureAwait(false);
                if (read != length)
                {
                    throw Fail(stage, BackupPipelineReasons.StagedFileChanged,
                        "The staged file changed while it was being checksummed.", kind: kind);
                }

                return (checksum, length);
            }
            catch (IOException exception)
            {
                throw Fail(stage, failedReason, "The staged file could not be read. Check the agent's access to the staging directory.", exception, kind);
            }
        }
    }

    private FileStream OpenForRead(string fileName) =>
        new(_staging.FilePath(fileName), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
}
