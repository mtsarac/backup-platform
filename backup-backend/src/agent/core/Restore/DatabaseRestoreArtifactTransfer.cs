using System.Buffers;
using System.Security.Cryptography;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Encryption;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Restore;

internal sealed class DatabaseRestoreArtifactTransfer(DatabaseRestoreContext context)
{
    private const int CopyBufferSize = 1024 * 1024;

    private readonly DatabaseRestoreContext _context = context;

    public async Task DownloadAsync(IStorageProvider storage, CancellationToken cancellationToken)
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.DownloadingArtifact;
        _context.Tracker.Enter(stage);

        var name = ManagedBackupLayout.StagedFileName("restore", _context.StartedAt, Guid.NewGuid());
        if (_context.Usage is not null)
        {
            _context.Holds.Add(_context.Usage.Hold(name));
        }

        _context.StagedName = name;
        _context.StagedFiles.Add(name);

        Stream source;
        try
        {
            source = await storage.OpenReadAsync(_context.Request.StorageKey, cancellationToken).ConfigureAwait(false);
        }
        catch (StorageException exception)
        {
            throw _context.StorageFailure(stage, exception);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not RestoreStageFailedException)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.StorageUnavailable, RestorePipelineReasons.ReplicaReadFailed,
                "The storage failed unexpectedly. Details are in the agent log.", exception);
        }

        await using (source.ConfigureAwait(false))
        {
            FileStream target;
            try
            {
                target = StagedFile.CreateNew(_context.Staging.FilePath(name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw StagingWriteFailure(stage, exception);
            }

            await using (target.ConfigureAwait(false))
            {
                await CopyAsync(source, target, stage, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task CopyAsync(Stream source, FileStream target, RestoreExecutionStage stage, CancellationToken cancellationToken)
    {
        var expected = _context.Request.ExpectedSizeBytes;
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        using var hash = _context.Request.VerifyChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        try
        {
            while (true)
            {
                int read;
                try
                {
                    read = await source.ReadAsync(buffer.AsMemory(0, CopyBufferSize), cancellationToken).ConfigureAwait(false);
                }
                catch (StorageException exception)
                {
                    throw _context.StorageFailure(stage, exception);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw _context.Fail(stage, RestoreAgentFailureCodes.ArtifactTransferFailed, RestorePipelineReasons.ReplicaReadFailed,
                        "The replica could not be read completely from storage.", exception);
                }

                if (read == 0)
                {
                    break;
                }

                if (_context.CopiedBytes + read > expected)
                {
                    _context.CopyOverflow = true;
                    break;
                }

                hash?.AppendData(buffer, 0, read);
                try
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw StagingWriteFailure(stage, exception);
                }

                _context.CopiedBytes += read;
                _context.Tracker.Report(stage, _context.CopiedBytes * 100.0 / expected, _context.CopiedBytes, expected);
            }

            try
            {
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw StagingWriteFailure(stage, exception);
            }

            if (hash is not null)
            {
                _context.CopiedChecksum = ContentChecksum.Sha256(hash.GetHashAndReset());
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void VerifyChecksum()
    {
        const RestoreExecutionStage stage = RestoreExecutionStage.VerifyingChecksum;
        _context.Tracker.Enter(stage);
        var expected = _context.Request.ExpectedSizeBytes;

        var staged = _context.Staging.FileLength(_context.StagedName!);
        if (staged is null)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.StagingInvalid, RestorePipelineReasons.StagedFileMissing,
                "The staged copy of the backup disappeared before it could be verified.");
        }

        if (_context.CopyOverflow || _context.CopiedBytes != expected || staged != expected)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.ChecksumMismatch, RestorePipelineReasons.ReplicaSizeMismatch,
                "The replica read from storage has a different size than when it was published, so it cannot be trusted.");
        }

        if (!_context.Request.VerifyChecksum)
        {
            _context.Warnings.Add(new BackupWarning(
                RestorePipelineReasons.ChecksumNotVerified,
                "Checksum verification was turned off for this restore: the replica's bytes were not compared with the checksum recorded when it was published."));
            _context.Tracker.Report(stage, 100, expected, expected);
            return;
        }

        if (_context.CopiedChecksum != _context.Request.ExpectedChecksum)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.ChecksumMismatch, RestorePipelineReasons.ReplicaChecksumMismatch,
                "The replica read from storage has a different checksum than when it was published, so it cannot be trusted.");
        }

        _context.ChecksumVerified = true;
        _context.Tracker.Report(stage, 100, expected, expected);
    }

    public async Task DecryptAsync(CancellationToken cancellationToken)
    {
        if (_context.Request.Decryption is not { } decryption)
        {
            return;
        }

        const RestoreExecutionStage stage = RestoreExecutionStage.VerifyingChecksum;
        var ciphertextName = _context.StagedName!;
        var plaintextName = ManagedBackupLayout.StagedFileName("restore", _context.StartedAt, Guid.NewGuid());
        if (_context.Usage is not null)
        {
            _context.Holds.Add(_context.Usage.Hold(plaintextName));
        }

        _context.StagedFiles.Add(plaintextName);
        try
        {
            await using var ciphertext = new FileStream(_context.Staging.FilePath(ciphertextName), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var plaintext = StagedFile.CreateNew(_context.Staging.FilePath(plaintextName));
            await BpeDecryptor.DecryptAsync(ciphertext, plaintext, async (recipients, token) =>
            {
                if (!recipients.Any(recipient => recipient.Type == BpeRecipientType.TenantWrap))
                {
                    throw new BpeFormatException("The artifact has no tenant recipient.");
                }

                return await decryption.UnwrapDek(token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            await plaintext.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactKeyUnavailableException exception)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.ArtifactKeyUnavailable, RestorePipelineReasons.ArtifactKeyUnavailable,
                "The key of the encrypted backup could not be obtained, so the backup was not decrypted.", exception);
        }
        catch (BpeFormatException exception)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.ChecksumMismatch, RestorePipelineReasons.ArtifactAuthenticationFailed,
                "The encrypted backup failed authentication (corrupt, tampered with, or the wrong key), so it was not restored.", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StagingWriteFailure(stage, exception);
        }

        ContentChecksum actual;
        try
        {
            await using var decrypted = new FileStream(_context.Staging.FilePath(plaintextName), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            actual = await ContentHasher.ComputeSha256Async(decrypted, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StagingWriteFailure(stage, exception);
        }

        if (actual != decryption.SourceChecksum)
        {
            throw _context.Fail(stage, RestoreAgentFailureCodes.ChecksumMismatch, RestorePipelineReasons.SourceChecksumMismatch,
                "The decrypted backup does not match the checksum recorded when it was taken, so it cannot be trusted.");
        }

        _context.StagedName = plaintextName;
        _context.Staging.TryDeleteFile(ciphertextName);
    }

    private RestoreStageFailedException StagingWriteFailure(RestoreExecutionStage stage, Exception exception) =>
        DatabaseRestoreExecution.IsDiskFull(exception)
            ? _context.Fail(stage, RestoreAgentFailureCodes.InsufficientDiskSpace, RestorePipelineReasons.StagingInsufficientSpace,
                "The staging volume ran out of space while the backup file was being copied.", exception)
            : _context.Fail(stage, RestoreAgentFailureCodes.StagingInvalid, RestorePipelineReasons.StagingWriteFailed,
                "The backup file could not be written to the staging directory. Check the agent's access to it.", exception);
}
