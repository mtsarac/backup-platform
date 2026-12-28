using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using BackupPlatform.StorageProviders.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace BackupPlatform.StorageProviders.Sftp;

public sealed record SftpFolderEntry(string Name, string Path, bool CanOpen);

public sealed record SftpFolderListing(string LoginFolder, string CurrentFolder, string ResolvedBaseDirectory, IReadOnlyList<SftpFolderEntry> Entries, bool Truncated);

public sealed class SftpStorageProvider : IStorageProvider, IDefaultFolderProvider
{
    public static StorageProviderId ProviderId { get; } = new("sftp");

    public static StorageCapabilities SftpCapabilities { get; } = new([
        StorageCapabilityIds.Read,
        StorageCapabilityIds.Delete,
        StorageCapabilityIds.AtomicPublish,
        StorageCapabilityIds.Resume,
        StorageCapabilityIds.VerifyAbsence
    ]);
    public const int MaximumFolderEntries = 500;

    private const int StreamBufferSize = 64 * 1024;
    private const int CheckpointIntervalBytes = 8 * 1024 * 1024;
    private const string CheckpointState = "sftp-v1";

    private readonly SftpStorageOptions _options;
    private readonly SftpNetworkOptions _network;
    private readonly SftpPathResolver _pathResolver;
    private readonly SftpSessionManager _sessionManager;
    private readonly SemaphoreSlim _baseGate = new(1, 1);
    private volatile string? _resolvedBaseDirectory;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyedLocks = new(StringComparer.Ordinal);

    public SftpStorageProvider(
        SftpStorageOptions options,
        Func<CancellationToken, ValueTask<SftpCredential>> credentials,
        SftpNetworkOptions? network = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentials);

        _network = network ?? new SftpNetworkOptions();
        SftpConfiguration.Validate(options, _network);

        _options = options;
        _pathResolver = new SftpPathResolver(options);
        _sessionManager = new SftpSessionManager(options, credentials, _network);
    }

    public StorageProviderId Id => ProviderId;

    public StorageTopology Topology => StorageTopology.BackendRelayed;

    public StorageCapabilities Capabilities => SftpCapabilities;
    public async Task<string> GetResolvedBaseDirectoryAsync(CancellationToken cancellationToken)
    {
        await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
        return _resolvedBaseDirectory!;
    }

    private async Task<string> ResolveCheckedRemotePathAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
        return _pathResolver.ResolveCheckedRemotePath(key);
    }

    private async Task EnsureBaseDirectoryAsync(CancellationToken cancellationToken)
    {
        if (_resolvedBaseDirectory is not null) return;
        await _baseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_resolvedBaseDirectory is not null) return;
            string resolved;
            if (!string.IsNullOrWhiteSpace(_options.RemoteBaseDirectory))
            {
                resolved = SftpConfiguration.NormalizeRemoteBaseDirectory(_options.RemoteBaseDirectory);
            }
            else
            {
                var loginFolder = await _sessionManager.ResolveLoginFolderAsync(cancellationToken).ConfigureAwait(false);
                resolved = SftpConfiguration.ResolveRemoteBaseDirectory(null, loginFolder);
            }
            _pathResolver.SetRemoteBaseDirectory(resolved);
            _resolvedBaseDirectory = resolved;
        }
        finally { _baseGate.Release(); }
    }
    public async Task<string> EnsureDefaultFolderAsync(CancellationToken cancellationToken)
    {
        await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(_options.RemoteBaseDirectory)) return _resolvedBaseDirectory!;
        var resolved = _resolvedBaseDirectory!;
        var parent = resolved[..^SftpConfiguration.DefaultFolderName.Length].TrimEnd('/');
        if (parent.Length == 0) parent = "/";
        try { await CreateFolderAsync(parent, SftpConfiguration.DefaultFolderName, cancellationToken).ConfigureAwait(false); }
        catch (StorageException ex) when (ex.Kind == StorageFailureKind.AlreadyExists) { }
        return resolved;
    }

    public async Task<SftpFolderListing> ListFoldersAsync(string folder, CancellationToken cancellationToken)
    {
        await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
        var normalized = SftpConfiguration.NormalizeFolderPath(folder);
        using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);
        var loginFolder = await ReadLoginFolderAsync(client, cancellationToken).ConfigureAwait(false);
        var entries = new List<SftpFolderEntry>();
        var truncated = false;
        try
        {
            await foreach (var item in client.ListDirectoryAsync(normalized, cancellationToken).ConfigureAwait(false))
            {
                if (item.Name is "." or ".." || !item.IsDirectory || item.IsSymbolicLink) continue;
                if (entries.Count == MaximumFolderEntries) { truncated = true; break; }
                var path = normalized == "/" ? "/" + item.Name : normalized + "/" + item.Name;
                var canOpen = item.OwnerCanExecute || item.GroupCanExecute || item.OthersCanExecute;
                entries.Add(new SftpFolderEntry(item.Name, path, canOpen));
            }
        }
        catch (SftpPathNotFoundException ex)
        {
            throw new StorageException(StorageFailureKind.NotFound, "SFTP folder does not exist.", ex);
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new StorageException(StorageFailureKind.AccessDenied, "SFTP folder cannot be listed.", ex);
        }
        catch (Exception ex) when (ex is not StorageException and not OperationCanceledException)
        {
            throw SftpExceptionMapper.Map(ex, "Failed to list SFTP folders.");
        }
        return new SftpFolderListing(loginFolder, normalized, _resolvedBaseDirectory!, entries, truncated);
    }

    public async Task<SftpFolderEntry> CreateFolderAsync(string parent, string name, CancellationToken cancellationToken)
    {
        await EnsureBaseDirectoryAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(name) || name.Contains('/'))
            throw new ArgumentException("SFTP folder name must be a single segment.", nameof(name));
        var normalizedParent = SftpConfiguration.NormalizeFolderPath(parent);
        var path = SftpConfiguration.NormalizeFolderPath(normalizedParent == "/" ? "/" + name : normalizedParent + "/" + name);
        using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);
        var current = string.Empty;
        foreach (var segment in (normalizedParent == "/" ? string.Empty : normalizedParent).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + segment;
            try
            {
                var attrs = await client.GetAttributesAsync(current, cancellationToken).ConfigureAwait(false);
                if (attrs.IsSymbolicLink) throw new StorageException(StorageFailureKind.AccessDenied, "SFTP folder path traverses a symbolic link.");
            }
            catch (SftpPathNotFoundException ex)
            {
                throw new StorageException(StorageFailureKind.NotFound, "SFTP parent folder does not exist.", ex);
            }
        }
        try
        {
            await client.CreateDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (SftpPermissionDeniedException ex)
        {
            throw new StorageException(StorageFailureKind.AccessDenied, "SFTP folder cannot be created.", ex);
        }
        catch (Exception ex) when (ex is not StorageException and not OperationCanceledException)
        {
            try
            {
                var attrs = await client.GetAttributesAsync(path, cancellationToken).ConfigureAwait(false);
                if (attrs.IsDirectory) throw new StorageException(StorageFailureKind.AlreadyExists, "SFTP folder already exists.");
            }
            catch (SftpPathNotFoundException) { }
            throw SftpExceptionMapper.Map(ex, "Failed to create SFTP folder.");
        }
        return new SftpFolderEntry(name, path, true);
    }

    private static async Task<string> ReadLoginFolderAsync(SftpClient client, CancellationToken cancellationToken)
    {
        await foreach (var item in client.ListDirectoryAsync(".", cancellationToken).ConfigureAwait(false))
        {
            if (item.Name == "." && !string.IsNullOrWhiteSpace(item.FullName)) return SftpSessionManager.Canonicalize(item.FullName);
        }
        throw new StorageException(StorageFailureKind.Io, "SFTP server did not report the login folder.");
    }

    public async Task<StorageObjectMetadata> PutAsync(
        StorageObjectKey key,
        Stream content,
        StoragePutOptions options,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);

        if (!content.CanRead)
        {
            throw new ArgumentException("The content stream must be readable.", nameof(content));
        }

        if (options.ExpectedLength is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The expected length must not be negative.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        var tempRemotePath = SftpPathResolver.DeterministicTempPath(finalRemotePath);

        var keyLock = _keyedLocks.GetOrAdd(finalRemotePath, _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        SftpClient? client = null;
        var uploadedTemp = false;
        var published = false;
        try
        {
            client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);
            var existing = await TryGetItemAsync(client, finalRemotePath, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                if (options.Overwrite == StorageOverwritePolicy.Fail)
                {
                    if (options.ExpectedChecksum is not null)
                    {
                        var verified = await VerifyInternalAsync(client, key, finalRemotePath, new StorageVerificationExpectation(existing.Attributes.Size, options.ExpectedChecksum), cancellationToken).ConfigureAwait(false);
                        if (verified.Status == StorageVerificationStatus.Verified)
                        {
                            return new StorageObjectMetadata(
                                new StorageLocation(Id, key),
                                existing.Attributes.Size,
                                options.ExpectedChecksum,
                                new DateTimeOffset(existing.LastWriteTimeUtc, TimeSpan.Zero));
                        }
                    }

                    throw new StorageException(StorageFailureKind.AlreadyExists, "Target object already exists.");
                }

                if (existing.IsSymbolicLink || existing.IsDirectory)
                {
                    throw new StorageException(StorageFailureKind.AccessDenied, "Existing target is not a regular file.");
                }
            }

            var existingTemp = await TryGetItemAsync(client, tempRemotePath, cancellationToken).ConfigureAwait(false);
            if (existingTemp is not null)
            {
                if (existingTemp.IsSymbolicLink || existingTemp.IsDirectory)
                {
                    throw new StorageException(StorageFailureKind.AccessDenied, "Stale partial upload is not a regular file.");
                }

                if (options.RecordCheckpointAsync is null) await client.DeleteFileAsync(tempRemotePath, cancellationToken).ConfigureAwait(false);
            }

            var directoryPath = finalRemotePath[..finalRemotePath.LastIndexOf('/')];
            await EnsureDirectoryRecursiveAsync(client, directoryPath, cancellationToken).ConfigureAwait(false);

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long totalWritten = 0;
            if (options.RecordCheckpointAsync is not null && existingTemp is not null)
            {
                if (existingTemp.Attributes.Size > options.ExpectedLength)
                    throw new StorageException(StorageFailureKind.IntegrityMismatch, "The retained SFTP prefix cannot be verified.");
                if (content.CanSeek) content.Position = 0;
                await using var prefix = await client.OpenAsync(tempRemotePath, FileMode.Open, FileAccess.Read, cancellationToken).ConfigureAwait(false);
                var local = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
                var remote = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
                try
                {
                    while (totalWritten < existingTemp.Attributes.Size)
                    {
                        var count = (int)Math.Min(StreamBufferSize, existingTemp.Attributes.Size - totalWritten);
                        await content.ReadExactlyAsync(local.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                        await prefix.ReadExactlyAsync(remote.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                        if (!CryptographicOperations.FixedTimeEquals(local.AsSpan(0, count), remote.AsSpan(0, count)))
                            throw new StorageException(StorageFailureKind.IntegrityMismatch, "The retained SFTP prefix does not match the artifact.");
                        hasher.AppendData(local, 0, count);
                        totalWritten += count;
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(local); ArrayPool<byte>.Shared.Return(remote); }
            }
            if (options.RecordCheckpointAsync is { } started)
                await started(new(totalWritten, CheckpointState), cancellationToken).ConfigureAwait(false);

            using (var transferCts = new CancellationTokenSource(_network.TransferTimeout + options.TransferAllowance))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, transferCts.Token))
            {
                await using (var remoteStream = await client.OpenAsync(tempRemotePath,
                    options.RecordCheckpointAsync is not null && existingTemp is not null ? FileMode.Open : FileMode.CreateNew, FileAccess.Write, linkedCts.Token).ConfigureAwait(false))
                {
                    uploadedTemp = true;
                    remoteStream.Position = totalWritten;
                    var lastCheckpoint = totalWritten;
                    var buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
                    try
                    {
                        int bytesRead;
                        while ((bytesRead = await content.ReadAsync(buffer.AsMemory(0, StreamBufferSize), linkedCts.Token).ConfigureAwait(false)) > 0)
                        {
                            await remoteStream.WriteAsync(buffer.AsMemory(0, bytesRead), linkedCts.Token).ConfigureAwait(false);
                            hasher.AppendData(buffer, 0, bytesRead);
                            totalWritten += bytesRead;
                            if (options.RecordCheckpointAsync is { } checkpoint && totalWritten - lastCheckpoint >= CheckpointIntervalBytes)
                            {
                                await remoteStream.FlushAsync(linkedCts.Token).ConfigureAwait(false);
                                await checkpoint(new(totalWritten, CheckpointState), linkedCts.Token).ConfigureAwait(false);
                                lastCheckpoint = totalWritten;
                            }
                            progress?.Report(totalWritten);
                        }

                        await remoteStream.FlushAsync(linkedCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
            }

            var actualChecksum = ContentChecksum.Sha256(hasher.GetHashAndReset());

            if (options.ExpectedLength is not null && options.ExpectedLength.Value != totalWritten)
            {
                throw new StorageException(
                    StorageFailureKind.IntegrityMismatch,
                    $"Uploaded length {totalWritten} does not match expected length {options.ExpectedLength.Value}.");
            }

            if (options.ExpectedChecksum is not null && options.ExpectedChecksum != actualChecksum)
            {
                throw new StorageException(
                    StorageFailureKind.IntegrityMismatch,
                    $"Uploaded checksum {actualChecksum} does not match expected checksum {options.ExpectedChecksum}.");
            }

            using (var readbackCts = new CancellationTokenSource(_network.TransferTimeout))
            using (var linkedReadbackCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, readbackCts.Token))
            {
                await using var readbackStream = await client.OpenAsync(tempRemotePath, FileMode.Open, FileAccess.Read, linkedReadbackCts.Token).ConfigureAwait(false);
                var readbackChecksum = await ContentHasher.ComputeSha256Async(readbackStream, null, linkedReadbackCts.Token).ConfigureAwait(false);
                if (readbackChecksum != actualChecksum)
                {
                    throw new StorageException(
                        StorageFailureKind.IntegrityMismatch,
                        "Readback verification of uploaded file failed.");
                }
            }

            if (options.Overwrite == StorageOverwritePolicy.Replace && existing is not null)
            {
                await client.DeleteFileAsync(finalRemotePath, cancellationToken).ConfigureAwait(false);
            }

            await client.RenameFileAsync(tempRemotePath, finalRemotePath, cancellationToken).ConfigureAwait(false);
            uploadedTemp = false;
            published = true;

            var finalItem = await TryGetItemAsync(client, finalRemotePath, cancellationToken).ConfigureAwait(false);
            var lastModified = finalItem is not null
                ? new DateTimeOffset(finalItem.LastWriteTimeUtc, TimeSpan.Zero)
                : DateTimeOffset.UtcNow;

            return new StorageObjectMetadata(new StorageLocation(Id, key), totalWritten, actualChecksum, lastModified);
        }
        catch (Exception ex)
        {
            if (uploadedTemp && options.RecordCheckpointAsync is null)
            {
                try
                {
                    await client!.DeleteFileAsync(tempRemotePath, CancellationToken.None).ConfigureAwait(false);
                    uploadedTemp = false;
                }
                catch (SftpPathNotFoundException)
                {
                    uploadedTemp = false;
                }
                catch
                {
                }
            }

            var mapped = SftpExceptionMapper.Map(ex, "Failed to upload object to SFTP.");
            if (uploadedTemp || published)
            {
                var remainingKey = published ? key : new StorageObjectKey(tempRemotePath[(_pathResolver.ConnectionRoot.Length + 1)..]);
                mapped = new StorageException(mapped.Kind, mapped.Message, ex, true, remainingKey);
            }
            if (ex is OperationCanceledException)
            {
                if (mapped.ObjectMayRemain) ex.Data[nameof(StorageException)] = mapped;
                throw;
            }
            throw mapped;
        }
        finally
        {
            client?.Dispose();
            keyLock.Release();
        }
    }

    public async Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var item = await TryGetItemAsync(client, finalRemotePath, cancellationToken).ConfigureAwait(false);
            return item is not null && !item.IsDirectory && !item.IsSymbolicLink;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw SftpExceptionMapper.Map(ex, "Failed to check object existence on SFTP.");
        }
    }

    public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var item = await TryGetItemAsync(client, finalRemotePath, cancellationToken).ConfigureAwait(false);
            if (item is null || item.IsDirectory || item.IsSymbolicLink)
            {
                return null;
            }

            return new StorageObjectMetadata(
                new StorageLocation(Id, key),
                item.Attributes.Size,
                null,
                new DateTimeOffset(item.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw SftpExceptionMapper.Map(ex, "Failed to get object metadata from SFTP.");
        }
    }

    public async Task<StorageVerificationResult> VerifyAsync(
        StorageObjectKey key,
        StorageVerificationExpectation expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);

        return await VerifyInternalAsync(client, key, finalRemotePath, expected, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var item = await TryGetItemAsync(client, finalRemotePath, cancellationToken).ConfigureAwait(false);
            if (item is null || item.IsDirectory || item.IsSymbolicLink)
            {
                client.Dispose();
                throw new StorageException(StorageFailureKind.NotFound, "The stored object does not exist on SFTP.");
            }

            var remoteStream = await client.OpenAsync(finalRemotePath, FileMode.Open, FileAccess.Read, cancellationToken).ConfigureAwait(false);
            return new SftpReadStream(client, remoteStream, _network.TransferTimeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            client.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            client.Dispose();
            throw SftpExceptionMapper.Map(ex, "Failed to open SFTP object for read.");
        }
    }

    public async Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        var keyLock = _keyedLocks.GetOrAdd(finalRemotePath, _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);
            var deleted = await DeleteFileIfPresentAsync(client, finalRemotePath, cancellationToken).ConfigureAwait(false);
            var fileName = key.Segments[^1];
            if (fileName.StartsWith('.') && fileName.EndsWith(".partial", StringComparison.Ordinal))
            {
                return deleted;
            }

            var deletedPartial = await DeleteFileIfPresentAsync(client,
                SftpPathResolver.DeterministicTempPath(finalRemotePath), cancellationToken).ConfigureAwait(false);
            return deleted || deletedPartial;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw SftpExceptionMapper.Map(ex, "Failed to delete SFTP object.");
        }
        finally
        {
            keyLock.Release();
        }
    }

    private static async Task<bool> DeleteFileIfPresentAsync(SftpClient client, string remotePath, CancellationToken token)
    {
        var item = await TryGetItemAsync(client, remotePath, token).ConfigureAwait(false);
        if (item is null) return false;
        if (item.IsDirectory || item.IsSymbolicLink)
            throw new StorageException(StorageFailureKind.AccessDenied, "Target to delete is not a regular file.");

        try
        {
            await client.DeleteFileAsync(remotePath, token).ConfigureAwait(false);
        }
        catch (SftpPathNotFoundException)
        {
        }
        if (await TryGetItemAsync(client, remotePath, token).ConfigureAwait(false) is not null)
            throw new StorageException(StorageFailureKind.Io, "File still exists after deletion.");
        return true;
    }

    public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (providerState != CheckpointState)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "Invalid retained upload identity.");

        var finalRemotePath = await ResolveCheckedRemotePathAsync(key, cancellationToken).ConfigureAwait(false);
        var keyLock = _keyedLocks.GetOrAdd(finalRemotePath, _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            using var client = await _sessionManager.CreateConnectedClientAsync(cancellationToken).ConfigureAwait(false);
            await DeleteFileIfPresentAsync(client, SftpPathResolver.DeterministicTempPath(finalRemotePath), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw SftpExceptionMapper.Map(ex, "Failed to remove the unfinished SFTP upload.");
        }
        finally
        {
            keyLock.Release();
        }
    }

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(
        StorageObjectKey? prefix,
        DateTimeOffset modifiedBefore,
        CancellationToken cancellationToken)
    {
        throw new StorageException(StorageFailureKind.NotSupported, "Enumeration is not supported for SFTP backend relayed storage.");
    }

    private async Task<StorageVerificationResult> VerifyInternalAsync(
        SftpClient client,
        StorageObjectKey key,
        string remotePath,
        StorageVerificationExpectation expected,
        CancellationToken cancellationToken)
    {
        var location = new StorageLocation(Id, key);
        try
        {
            var item = await TryGetItemAsync(client, remotePath, cancellationToken).ConfigureAwait(false);
            if (item is null)
            {
                return new StorageVerificationResult(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ReadBack, null, null);
            }

            if (item.IsDirectory || item.IsSymbolicLink)
            {
                return new StorageVerificationResult(location, StorageVerificationStatus.Inconclusive, StorageVerificationMethod.ReadBack, null, null);
            }

            var size = item.Attributes.Size;
            if (size != expected.SizeBytes)
            {
                return new StorageVerificationResult(location, StorageVerificationStatus.SizeMismatch, StorageVerificationMethod.ReadBack, size, null);
            }

            using var transferCts = new CancellationTokenSource(_network.TransferTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, transferCts.Token);

            await using var stream = await client.OpenAsync(remotePath, FileMode.Open, FileAccess.Read, linkedCts.Token).ConfigureAwait(false);
            var actual = await ContentHasher.ComputeSha256Async(stream, null, linkedCts.Token).ConfigureAwait(false);

            var status = actual == expected.Checksum ? StorageVerificationStatus.Verified : StorageVerificationStatus.ChecksumMismatch;
            return new StorageVerificationResult(location, status, StorageVerificationMethod.ReadBack, size, actual);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw SftpExceptionMapper.Map(ex, "Failed to verify SFTP object.");
        }
    }

    private static async Task<ISftpFile?> TryGetItemAsync(SftpClient client, string remotePath, CancellationToken cancellationToken)
    {
        var lastSlash = remotePath.LastIndexOf('/');
        var parentDir = remotePath[..lastSlash];
        var fileName = remotePath[(lastSlash + 1)..];

        try
        {
            if (!await client.ExistsAsync(parentDir, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            await foreach (var item in client.ListDirectoryAsync(parentDir, cancellationToken).ConfigureAwait(false))
            {
                if (item.Name == fileName)
                {
                    return item;
                }
            }

            return null;
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    private static async Task EnsureDirectoryRecursiveAsync(SftpClient client, string directoryPath, CancellationToken cancellationToken)
    {
        var segments = directoryPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;

        foreach (var segment in segments)
        {
            current += "/" + segment;
            try
            {
                var attrs = await client.GetAttributesAsync(current, cancellationToken).ConfigureAwait(false);
                if (attrs.IsSymbolicLink)
                {
                    throw new StorageException(StorageFailureKind.AccessDenied, "Directory path traverses symbolic link.");
                }
            }
            catch (SftpPathNotFoundException)
            {
                try
                {
                    await client.CreateDirectoryAsync(current, cancellationToken).ConfigureAwait(false);
                }
                catch (SftpPermissionDeniedException)
                {
                    throw;
                }
                catch (Exception)
                {
                    try
                    {
                        var attrs = await client.GetAttributesAsync(current, cancellationToken).ConfigureAwait(false);
                        if (attrs.IsSymbolicLink)
                        {
                            throw new StorageException(StorageFailureKind.AccessDenied, "Directory path traverses symbolic link.");
                        }
                    }
                    catch
                    {
                        throw;
                    }
                }
            }
        }
    }

    private sealed class SftpReadStream : Stream
    {
        private readonly SftpClient _client;
        private readonly Stream _innerStream;
        private readonly CancellationTokenSource _deadlineCts;
        private readonly CancellationTokenRegistration _callerRegistration;
        private bool _disposed;

        public SftpReadStream(SftpClient client, Stream innerStream, TimeSpan transferTimeout, CancellationToken callerToken)
        {
            _client = client;
            _innerStream = innerStream;
            _deadlineCts = new CancellationTokenSource(transferTimeout);
            _callerRegistration = callerToken.Register(() =>
            {
                try { _deadlineCts.Cancel(); } catch { }
            });
        }

        public override bool CanRead => !_disposed && _innerStream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _innerStream.Length;
        public override long Position
        {
            get => _innerStream.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => _innerStream.Flush();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), _deadlineCts.Token).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var combined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _deadlineCts.Token);
            try
            {
                return await _innerStream.ReadAsync(buffer, combined.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_deadlineCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new StorageException(StorageFailureKind.Timeout, "SFTP read operation exceeded deadline.");
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                _callerRegistration.Dispose();
                _deadlineCts.Dispose();
                try { _innerStream.Dispose(); } catch { }
                try { _client.Dispose(); } catch { }
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                _callerRegistration.Dispose();
                _deadlineCts.Dispose();
                try { await _innerStream.DisposeAsync().ConfigureAwait(false); } catch { }
                try { _client.Dispose(); } catch { }
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
