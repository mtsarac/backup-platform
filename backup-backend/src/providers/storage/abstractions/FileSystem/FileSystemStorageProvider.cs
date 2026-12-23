using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace BackupPlatform.StorageProviders.Abstractions.FileSystem;

public abstract class FileSystemStorageProvider : IStorageProvider
{
    private const int BlockSize = 1024 * 1024;

    public static StorageCapabilities FileSystemCapabilities { get; } = new([
        StorageCapabilityIds.Delete,
        StorageCapabilityIds.AtomicPublish,
        StorageCapabilityIds.Enumerate,
        StorageCapabilityIds.VerifyAbsence,
        StorageCapabilityIds.Resume,
        StorageCapabilityIds.Read
    ]);

    private const string TemporarySuffix = ".partial";
    private const int TemporaryTokenLength = 32;

    private static readonly EnumerationOptions ListOptions = new()
    {
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false
    };

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;
    private readonly string _rootWithSeparator;
    private readonly string[] _keyPrefix;
    private readonly Action? _rootGuard;
    private readonly Func<Action>? _beginWriteGuard;
    private readonly bool _confineWrites;

    protected FileSystemStorageProvider(
        StorageProviderId id,
        StorageTopology topology,
        string rootDirectory,
        IReadOnlyList<string>? keyPrefix = null,
        Action? rootGuard = null,
        Func<Action>? beginWriteGuard = null,
        bool confineWrites = false)
    {
        ArgumentNullException.ThrowIfNull(id);
        Id = id;
        Topology = topology;
        _root = FileSystemStorageRoot.Normalize(rootDirectory);
        _rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        _keyPrefix = [.. (keyPrefix ?? []).Select(ValidatePrefixSegment)];
        _rootGuard = rootGuard;
        _beginWriteGuard = beginWriteGuard;
        _confineWrites = confineWrites;
        Capabilities = FileSystemCapabilities;
    }

    public StorageProviderId Id { get; }

    public StorageTopology Topology { get; }

    public StorageCapabilities Capabilities { get; }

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

        if (options.ContentOffset < 0 || (options.ExpectedLength is { } totalLength && options.ContentOffset > totalLength))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The content offset is out of range.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var published = false;
        string? temporaryPath = null;
        string? temporaryName = null;
        ConfinedDirectory? confined = null;
        Action? checkWrite = null;
        var safeToClean = true;
        void CheckWrite()
        {
            try { checkWrite?.Invoke(); }
            catch { safeToClean = false; throw; }
        }
        try
        {
            checkWrite = _beginWriteGuard?.Invoke();
            var segments = new List<string>(_keyPrefix);
            segments.AddRange(key.Segments);
            var finalPath = ResolveCheckedPath([.. segments]);
            var finalName = segments[^1];
            confined = _confineWrites ? ConfinedDirectory.Open(_root) : null;
            if (confined is not null)
                confined.EnsureDirectory(segments.Take(segments.Count - 1).ToArray());
            var directory = Path.GetDirectoryName(finalPath)!;
            if (confined is null)
                Directory.CreateDirectory(directory);

            if (options.RecordCheckpointAsync is not null && options.ExpectedChecksum is { } expectedChecksum && options.ExpectedLength is { } expectedLength)
            {
                var existing = confined is null
                    ? File.Exists(finalPath) ? await VerifyAsync(key, new(expectedLength, expectedChecksum), cancellationToken).ConfigureAwait(false) : null
                    : await VerifyConfinedAsync(key, confined, finalName, new(expectedLength, expectedChecksum), cancellationToken).ConfigureAwait(false);
                if (existing?.Status == StorageVerificationStatus.Verified)
                {
                    CheckWrite();
                    var lastWrite = confined is null ? File.GetLastWriteTimeUtc(finalPath) : confined.GetLastWriteTimeUtc(finalName);
                    return new(new(Id, key), expectedLength, expectedChecksum, new DateTimeOffset(lastWrite, TimeSpan.Zero));
                }
            }

            if (confined is null)
                EnsureKeyIsFree(finalPath, options.Overwrite);
            else
                confined.EnsureKeyIsFree(finalName, options.Overwrite is StorageOverwritePolicy.Replace);

            temporaryName = options.Checkpoint?.ProviderState ?? TemporaryName(key.FileName);
            if (!IsRetainedUploadName(key, temporaryName))
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "Invalid retained upload identity.");
            if (confined is null)
            {
                temporaryPath = Path.Combine(directory, temporaryName);
                if (TryGetAttributes(temporaryPath, out var attributes) && (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new StorageException(StorageFailureKind.AccessDenied, "The retained upload is not a regular file.");
            }
            else
            {
                confined.RequireRegularOrMissing(temporaryName);
            }

            if (options.RecordCheckpointAsync is { } record)
                await record(new(options.Checkpoint?.VerifiedByteOffset ?? 0, temporaryName), cancellationToken).ConfigureAwait(false);
            options = options with { Checkpoint = new(options.Checkpoint?.VerifiedByteOffset ?? 0, temporaryName) };

            var writeMode = options.RecordCheckpointAsync is null && !options.KeepPartialOnFailure ? FileMode.CreateNew : FileMode.OpenOrCreate;
            long length;
            ContentChecksum checksum;
            if (confined is null)
            {
                await using var temporary = new FileStream(temporaryPath!, new FileStreamOptions
                {
                    Mode = writeMode,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                    BufferSize = 0
                });
                (length, checksum) = await WriteTemporaryAsync(temporary, content, options, progress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var temporary = confined.OpenFileStream(temporaryName, writeMode, FileAccess.ReadWrite);
                (length, checksum) = await WriteTemporaryAsync(temporary, content, options, progress, cancellationToken).ConfigureAwait(false);
            }

            CheckWrite();

            if (confined is null)
                Publish(temporaryPath!, finalPath, options.Overwrite);
            else
                confined.Publish(temporaryName, finalName, options.Overwrite is StorageOverwritePolicy.Replace);
            published = true;
            CheckWrite();
            var publishedWrite = confined is null ? File.GetLastWriteTimeUtc(finalPath) : confined.GetLastWriteTimeUtc(finalName);
            return new StorageObjectMetadata(new StorageLocation(Id, key), length, checksum, new DateTimeOffset(publishedWrite, TimeSpan.Zero));
        }
        catch (StorageException)
        {
            CheckWrite();
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CheckWrite();
            throw StorageIoErrors.Map(exception);
        }
        catch (OperationCanceledException)
        {
            try { CheckWrite(); }
            catch (StorageException) { }
            throw;
        }
        catch
        {
            CheckWrite();
            throw;
        }
        finally
        {
            if (safeToClean && !published && temporaryName is not null && options.RecordCheckpointAsync is null && !options.KeepPartialOnFailure)
            {
                if (confined is null)
                {
                    if (temporaryPath is not null)
                        DeleteQuietly(temporaryPath);
                }
                else
                {
                    confined.DeleteQuietly(temporaryName);
                }
            }
            confined?.Dispose();
        }
    }

    public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Execute(cancellationToken, () => File.Exists(ResolveCheckedPath(key)));
    }

    public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Execute(cancellationToken, () => ReadMetadata(key, ResolveCheckedPath(key)));
    }

    public async Task<StorageVerificationResult> VerifyAsync(
        StorageObjectKey key,
        StorageVerificationExpectation expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        var location = new StorageLocation(Id, key);
        try
        {
            var path = ResolveCheckedPath(key);
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return new StorageVerificationResult(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ReadBack, null, null);
            }

            var size = info.Length;
            await using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                BufferSize = 0
            });
            return await VerifyStreamAsync(location, stream, size, expected, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return new StorageVerificationResult(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ReadBack, null, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StorageIoErrors.Map(exception);
        }
    }

    private async Task<StorageVerificationResult> VerifyConfinedAsync(
        StorageObjectKey key,
        ConfinedDirectory confined,
        string name,
        StorageVerificationExpectation expected,
        CancellationToken cancellationToken)
    {
        var location = new StorageLocation(Id, key);
        SafeFileHandle handle;
        try
        {
            handle = confined.OpenFile(name, FileMode.Open, FileAccess.Read);
        }
        catch (StorageException error) when (error.Kind == StorageFailureKind.NotFound)
        {
            return new StorageVerificationResult(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ReadBack, null, null);
        }

        await using var stream = new FileStream(handle, FileAccess.Read, 1, isAsync: true);
        return await VerifyStreamAsync(location, stream, stream.Length, expected, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<StorageVerificationResult> VerifyStreamAsync(
        StorageLocation location,
        Stream stream,
        long size,
        StorageVerificationExpectation expected,
        CancellationToken cancellationToken)
    {
        if (size != expected.SizeBytes)
        {
            return new StorageVerificationResult(location, StorageVerificationStatus.SizeMismatch, StorageVerificationMethod.ReadBack, size, null);
        }

        var actual = await ContentHasher.ComputeSha256Async(stream, null, cancellationToken).ConfigureAwait(false);
        var status = actual == expected.Checksum ? StorageVerificationStatus.Verified : StorageVerificationStatus.ChecksumMismatch;
        return new StorageVerificationResult(location, status, StorageVerificationMethod.ReadBack, size, actual);
    }

    public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Execute<Stream>(cancellationToken, () =>
        {
            var path = ResolveCheckedPath(key);
            try
            {
                return new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.Read,
                    Share = FileShare.Read,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                    BufferSize = 0
                });
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new StorageException(StorageFailureKind.NotFound, "The stored object does not exist.", exception);
            }
        });
    }

    public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Execute(cancellationToken, () =>
        {
            if (!IsRetainedUploadName(key, providerState))
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "Invalid retained upload identity.");
            var temporaryPath = Path.Combine(Path.GetDirectoryName(ResolveCheckedPath(key))!, providerState);
            if (!TryGetAttributes(temporaryPath, out var attributes)) return true;
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new StorageException(StorageFailureKind.AccessDenied, "The retained upload is not a regular file.");
            File.Delete(temporaryPath);
            return true;
        });
    }

    public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Execute(cancellationToken, () =>
        {
            var path = ResolveCheckedPath(key);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        });
    }

    public async IAsyncEnumerable<StorageEntry> EnumerateAsync(
        StorageObjectKey? prefix,
        DateTimeOffset modifiedBefore,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = ResolveStartDirectory(prefix);
        if (start is null)
        {
            yield break;
        }

        var pending = new Stack<(string Path, string Key, bool IsStart)>();
        pending.Push((start, prefix?.Value ?? string.Empty, true));
        while (pending.Count > 0)
        {
            var (directory, relative, isStart) = pending.Pop();
            var children = ListDirectory(directory, isStart);
            if (children is null)
            {
                continue;
            }

            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                var childKey = relative.Length == 0 ? child.Name : relative + "/" + child.Name;
                if (child is DirectoryInfo)
                {
                    if (StorageObjectKey.TryCreate(childKey, out _))
                    {
                        pending.Push((child.FullName, childKey, false));
                    }

                    continue;
                }

                if (child is FileInfo file && Describe(file, childKey, modifiedBefore) is { } entry)
                {
                    yield return entry;
                }
            }
        }
    }

    private static string ValidatePrefixSegment(string segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (segment.Contains('/'))
        {
            throw new ArgumentException("A key prefix segment must not contain a separator.", nameof(segment));
        }

        return new StorageObjectKey(segment).Value;
    }

    private static Task<T> Execute<T>(CancellationToken cancellationToken, Func<T> operation)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        try
        {
            return Task.FromResult(operation());
        }
        catch (Exception exception) when (exception is StorageException or IOException or UnauthorizedAccessException)
        {
            return Task.FromException<T>(exception as StorageException ?? StorageIoErrors.Map(exception));
        }
    }

    private static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            attributes = default;
            return false;
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string TemporaryName(string finalName) => $".{finalName}.{Guid.NewGuid():N}{TemporarySuffix}";

    public static bool IsRetainedUploadName(StorageObjectKey key, string name)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(name);
        return name.Length == key.FileName.Length + 2 + TemporaryTokenLength + TemporarySuffix.Length
            && name.StartsWith("." + key.FileName + ".", StringComparison.Ordinal) && IsTemporaryName(name);
    }

    private static bool IsTemporaryName(string name)
    {
        const int tailLength = 1 + TemporaryTokenLength + 8;
        if (name.Length < 1 + 1 + tailLength || name[0] != '.' || !name.EndsWith(TemporarySuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var tokenStart = name.Length - TemporarySuffix.Length - TemporaryTokenLength;
        if (name[tokenStart - 1] != '.')
        {
            return false;
        }

        foreach (var c in name.AsSpan(tokenStart, TemporaryTokenLength))
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    private static List<FileSystemInfo>? ListDirectory(string path, bool isStart)
    {
        try
        {
            return [.. new DirectoryInfo(path).EnumerateFileSystemInfos("*", ListOptions)];
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return isStart ? throw StorageIoErrors.Map(exception) : null;
        }
    }

    private static StorageEntry? Describe(FileInfo file, string key, DateTimeOffset modifiedBefore)
    {
        try
        {
            var modified = file.LastWriteTimeUtc;
            if (modified >= modifiedBefore.UtcDateTime || !StorageObjectKey.TryCreate(key, out var objectKey))
            {
                return null;
            }

            var length = file.Length;
            var partial = IsTemporaryName(file.Name);
            return new StorageEntry(
                objectKey!,
                partial ? StorageEntryKind.UnpublishedUpload : StorageEntryKind.Object,
                length,
                new DateTimeOffset(modified, TimeSpan.Zero),
                partial ? ProbeInUse(file.FullName) : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool? ProbeInUse(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException exception) when (exception is not (FileNotFoundException or DirectoryNotFoundException))
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private StorageObjectMetadata? ReadMetadata(StorageObjectKey key, string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists
                ? new StorageObjectMetadata(new StorageLocation(Id, key), info.Length, null, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero))
                : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private string ResolveCheckedPath(StorageObjectKey key) => ResolveCheckedPath([.. _keyPrefix, .. key.Segments]);

    private string? ResolveStartDirectory(StorageObjectKey? prefix)
    {
        try
        {
            var path = ResolveCheckedPath(prefix is null ? _keyPrefix : [.. _keyPrefix, .. prefix.Segments]);
            return Directory.Exists(path) ? path : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StorageIoErrors.Map(exception);
        }
    }

    private string ResolveCheckedPath(string[] segments)
    {
        _rootGuard?.Invoke();
        if (!Directory.Exists(_root))
        {
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage root is not available.");
        }

        var current = _root;
        var inspect = true;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (!inspect)
            {
                continue;
            }

            if (!TryGetAttributes(current, out var attributes))
            {
                inspect = false;
                continue;
            }

            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage location contains a link, which is never followed.");
            }

            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                inspect = false;
            }
        }

        if (segments.Length == 0)
        {
            return _root;
        }

        var full = Path.GetFullPath(current);
        if (!full.StartsWith(_rootWithSeparator, PathComparison))
        {
            throw new StorageException(StorageFailureKind.AccessDenied, "The storage key resolves outside of the storage root.");
        }

        return full;
    }

    private static void EnsureKeyIsFree(string finalPath, StorageOverwritePolicy overwrite)
    {
        if (Directory.Exists(finalPath) || (overwrite == StorageOverwritePolicy.Fail && File.Exists(finalPath)))
        {
            throw new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key.");
        }
    }

    private static async Task<(long Length, ContentChecksum Checksum)> WriteTemporaryAsync(
        FileStream destination,
        Stream content,
        StoragePutOptions options,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
            try
            {
                var prefixLength = destination.Length;
                if (options.KeepPartialOnFailure)
                {
                    if (options.ContentOffset > prefixLength)
                        throw new StorageException(StorageFailureKind.InvalidConfiguration, "The retained upload is shorter than the resume offset.");
                    if (prefixLength > options.ContentOffset)
                    {
                        destination.SetLength(options.ContentOffset);
                        prefixLength = options.ContentOffset;
                    }
                    while (total < prefixLength)
                    {
                        var count = (int)Math.Min(BlockSize, prefixLength - total);
                        await destination.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, count);
                        total += count;
                    }
                }
                else
                {
                    if (options.ExpectedLength is { } bound && prefixLength > bound) throw LengthMismatch();
                    if (prefixLength > 0)
                    {
                        var remote = ArrayPool<byte>.Shared.Rent(BlockSize);
                        try
                        {
                            while (total < prefixLength)
                            {
                                var count = (int)Math.Min(BlockSize, prefixLength - total);
                                await content.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                                await destination.ReadExactlyAsync(remote.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                                if (!CryptographicOperations.FixedTimeEquals(buffer.AsSpan(0, count), remote.AsSpan(0, count)))
                                    throw new StorageException(StorageFailureKind.IntegrityMismatch, "The retained upload prefix does not match the artifact.");
                                hash.AppendData(buffer, 0, count);
                                total += count;
                            }
                        }
                        finally { ArrayPool<byte>.Shared.Return(remote); }
                    }
                }
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int read;
                    try
                    {
                        read = await content.ReadAsync(buffer.AsMemory(0, BlockSize), cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException exception)
                    {
                        throw new StorageException(StorageFailureKind.Io, "The content to store could not be read.", exception);
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (options.ExpectedLength is { } expectedLength && total > expectedLength)
                    {
                        throw LengthMismatch();
                    }

                    hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    if (options.RecordCheckpointAsync is { } checkpoint)
                    {
                        destination.Flush(flushToDisk: true);
                        await checkpoint(new(total, options.Checkpoint!.ProviderState), cancellationToken).ConfigureAwait(false);
                    }
                    progress?.Report(total);
                }
            }
            catch
            {
                if (options.KeepPartialOnFailure)
                {
                    try { destination.Flush(flushToDisk: true); } catch { }
                }
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (options.ExpectedLength is { } expected && total != expected)
            {
                throw LengthMismatch();
            }

            destination.Flush(flushToDisk: true);

        var checksum = ContentChecksum.Sha256(hash.GetHashAndReset());
        if (options.ExpectedChecksum is { } expectedChecksum && expectedChecksum != checksum)
        {
            throw new StorageException(StorageFailureKind.IntegrityMismatch, "The content checksum differs from the expected checksum.");
        }

        return (total, checksum);
    }

    private static StorageException LengthMismatch() =>
        new(StorageFailureKind.IntegrityMismatch, "The content length differs from the expected length.");

    private static void Publish(string temporaryPath, string finalPath, StorageOverwritePolicy overwrite)
    {
        try
        {
            if (overwrite == StorageOverwritePolicy.Replace || OperatingSystem.IsWindows())
            {
                File.Move(temporaryPath, finalPath, overwrite == StorageOverwritePolicy.Replace);
                return;
            }

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    if (RenameNoReplace(-100, temporaryPath, -100, finalPath, 1) == 0) return;
                    var error = Marshal.GetLastPInvokeError();
                    if (error is not (22 or 38 or 95)) ThrowPublishError(error);
                }
                catch (EntryPointNotFoundException) { }
            }

            if (Link(temporaryPath, finalPath) != 0) ThrowPublishError(Marshal.GetLastPInvokeError());
            DeleteQuietly(temporaryPath);
        }
        catch (IOException) when (overwrite == StorageOverwritePolicy.Fail && (File.Exists(finalPath) || Directory.Exists(finalPath)))
        {
            throw new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key.");
        }
    }

    private static void ThrowPublishError(int error)
    {
        if (error == 17) throw new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key.");
        if (error is 1 or 13) throw new UnauthorizedAccessException("Access to the storage was denied.");
        throw new IOException("The storage could not publish the object.", error);
    }

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameNoReplace(int oldDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        int newDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string source, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);
}
