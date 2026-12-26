using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Transport;

internal sealed class PresignedS3StorageProvider(
    HttpClient http,
    AgentBackendEndpoint endpoint,
    IAgentCredentialStore identities,
    string storageBasePath,
    Guid lease,
    Guid? destinationId,
    bool ownsUploadCleanup, HttpClient? remoteHttp = null, string? stagingDirectory = null) : IStorageProvider
{
    private const int PartBatchSize = 10;
    private const long MaxBatchBytes = 64L * 1024 * 1024;
    private static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly HttpClient _remote = remoteHttp ?? http;
    private readonly string _stagingDirectory = stagingDirectory ?? Path.GetTempPath();

    private string? _uploadId;
    private StorageObjectKey? _key;
    private long _expectedLength;
    private ContentChecksum? _expectedChecksum;
    private string? _completedETag;
    private string? _computedETag;
    private long _partSizeBytes;
    private int _partCount;

    public StorageProviderId Id { get; } = new("s3");

    public StorageTopology Topology => StorageTopology.AgentDirect;

    public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.Multipart, StorageCapabilityIds.Resume]);

    public async Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
        IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (options.Overwrite != StorageOverwritePolicy.Fail || options.ExpectedLength is not > 0 || options.ExpectedChecksum is null)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "A bounded, checksummed backup upload is required.");

        var resumed = ParseState(options.Checkpoint?.ProviderState);
        _expectedLength = options.ExpectedLength.Value;
        _key = key;
        _expectedChecksum = options.ExpectedChecksum;
        var start = await StartAsync(key, cancellationToken);
        _uploadId = start.UploadId;
        if (start.Completed)
        {
            if (start.SizeBytes != _expectedLength)
                throw new StorageException(StorageFailureKind.IntegrityMismatch, "The completed object does not match the upload.");
            _completedETag = start.ETag;
            _computedETag = ComputeMultipartETag(resumed?.Parts is { } saved ? ToUploadedParts(saved) : []);
            return new StorageObjectMetadata(new(Id, key), start.SizeBytes, _expectedChecksum, start.LastModifiedUtc);
        }
        if (start.PartSizeBytes <= 0 || start.PartCount <= 0)
            throw new StorageException(StorageFailureKind.Io, "The backend returned an invalid multipart grant.");
        _partSizeBytes = start.PartSizeBytes;
        _partCount = start.PartCount;

        var parts = ResumedParts(resumed, start.UploadId);
        var completed = false;
        var completionSent = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            var pending = new List<PreparedPart>(PartBatchSize);
            try
            {
                long total = 0;
                foreach (var part in parts)
                    total += await ConsumeAsync(content, hash, part, buffer, Math.Min(_partSizeBytes, _expectedLength - total), cancellationToken);

                for (var number = parts.Count + 1; total < _expectedLength; number++)
                {
                    var length = Math.Min(_partSizeBytes, _expectedLength - total);
                    var prepared = await PreparePartAsync(number, content, hash, buffer, length, cancellationToken);
                    pending.Add(prepared);
                    total += length;
                    if (pending.Count == PartBatchSize || pending.Sum(item => item.Length) >= MaxBatchBytes || total == _expectedLength)
                    {
                        await UploadBatchAsync(pending, parts, cancellationToken);
                        foreach (var item in pending) File.Delete(item.Path);
                        pending.Clear();
                        progress?.Report(total);
                        if (options.RecordCheckpointAsync is { } checkpoint)
                            await checkpoint(new StorageTransferCheckpoint(total, SerializeState(parts)), cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                if (await content.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) != 0
                    || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(_expectedChecksum.Hex)))
                    throw new StorageException(StorageFailureKind.IntegrityMismatch, "The upload did not match the expected content.");
            }
            finally
            {
                foreach (var item in pending) File.Delete(item.Path);
                ArrayPool<byte>.Shared.Return(buffer);
            }

            completionSent = true;
            var result = await SendBackendAsync<TaskStorageMultipartCompleteResponse>(HttpMethod.Post, "multipart/complete",
                JsonContent.Create(new TaskStorageMultipartCompleteRequest(_uploadId, parts.Select(part => new TaskStorageCompletedPart(part.Number, part.ETag)).ToArray())), key, cancellationToken);
            if (result.Key != key.Value || result.SizeBytes != _expectedLength)
                throw new StorageException(StorageFailureKind.IntegrityMismatch, "The completed object does not match the upload.");
            _completedETag = result.ETag;
            _computedETag = ComputeMultipartETag(parts);
            completed = true;
            return new StorageObjectMetadata(new(Id, key), result.SizeBytes, _expectedChecksum, result.LastModifiedUtc);
        }
        catch (Exception error)
        {
            if (!completed && !completionSent && (options.RecordCheckpointAsync is null
                || error is StorageException { Kind: StorageFailureKind.IntegrityMismatch }) && _uploadId is not null)
                await AbortQuietlyAsync();
            throw;
        }
    }

    public async Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
        (await HeadAsync(key, cancellationToken)).Exists;

    public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        var head = await HeadAsync(key, cancellationToken);
        return head.Exists ? new StorageObjectMetadata(new(Id, key), head.SizeBytes, null, head.LastModifiedUtc) : null;
    }

    public async Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken)
    {
        var location = new StorageLocation(Id, key);
        var head = await HeadAsync(key, cancellationToken);
        if (!head.Exists) return new(location, StorageVerificationStatus.Missing, StorageVerificationMethod.SizeOnly, null, null);
        if (head.SizeBytes != expected.SizeBytes)
            return new(location, StorageVerificationStatus.SizeMismatch, StorageVerificationMethod.SizeOnly, head.SizeBytes, null);
        if (_expectedChecksum is { } checksum && checksum != expected.Checksum)
            return new(location, StorageVerificationStatus.ChecksumMismatch, StorageVerificationMethod.SizeOnly, head.SizeBytes, null);
        if (_completedETag is { } completed && head.ETag is { } current && Normalize(completed) != Normalize(current))
            return new(location, StorageVerificationStatus.ChecksumMismatch, StorageVerificationMethod.SizeOnly, head.SizeBytes, null);
        if (_computedETag is { } computed && _completedETag is { } acknowledged && Normalize(computed) == Normalize(acknowledged))
            return new(location, StorageVerificationStatus.Verified, StorageVerificationMethod.ServerSideChecksum, head.SizeBytes, null);
        return await ReadBackAsync(key, expected, head.SizeBytes, cancellationToken);
    }

    public async Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        if (!ownsUploadCleanup || _uploadId is null || _completedETag is not null)
            throw new StorageException(StorageFailureKind.NotSupported, "Only an uncommitted upload owned by this operation can be aborted.");
        await SendBackendAsync(HttpMethod.Post, "multipart/abort", JsonContent.Create(new TaskStorageMultipartAbortRequest(_uploadId)), key, cancellationToken);
        return true;
    }

    public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
        throw new StorageException(StorageFailureKind.NotSupported, "A backup grant cannot read the stored object.");

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
        throw new StorageException(StorageFailureKind.NotSupported, "S3 enumeration is not available through this provider.");

    public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken)
    {
        var uploadId = ParseState(providerState)?.UploadId ?? _uploadId;
        if (uploadId is null)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "There is no multipart upload to abort.");
        await SendBackendAsync(HttpMethod.Post, "multipart/abort", JsonContent.Create(new TaskStorageMultipartAbortRequest(uploadId)),
            key, cancellationToken);
    }

    private async Task<TaskStorageMultipartStartResponse> StartAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        var start = await SendBackendAsync<TaskStorageMultipartStartResponse>(HttpMethod.Post, "intent",
            JsonContent.Create(new TaskStorageVerifyRequest(_expectedLength, _expectedChecksum!.Hex)), key, cancellationToken);
        if (start.Key != key.Value || string.IsNullOrWhiteSpace(start.UploadId))
            throw new StorageException(StorageFailureKind.Io, "The backend returned an invalid multipart grant.");
        return start;
    }

    private async Task<IReadOnlyList<TaskStoragePartGrant>> GrantPartsAsync(IReadOnlyList<int> numbers, IReadOnlyDictionary<int, string> digests,
        CancellationToken cancellationToken)
    {
        var granted = await SendBackendAsync<TaskStoragePartGrantResponse>(HttpMethod.Post, "multipart/parts",
            JsonContent.Create(new TaskStoragePartGrantRequest(_uploadId!, numbers,
                numbers.Select(number => new TaskStoragePartDigest(number, digests[number])).ToArray())), _key, cancellationToken);
        if (granted.Parts.Count != numbers.Count || numbers.Any(number => granted.Parts.All(part => part.PartNumber != number)))
            throw new StorageException(StorageFailureKind.Io, "The backend did not grant every requested part.");
        return granted.Parts;
    }

    private sealed record PreparedPart(int Number, string Path, long Length, byte[] Digest);

    private async Task<PreparedPart> PreparePartAsync(int number, Stream content, IncrementalHash hash, byte[] buffer, long length,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_stagingDirectory);
        var temporary = Path.Combine(_stagingDirectory, $"bp-s3-{Guid.NewGuid():N}.part");
        var fileOptions = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            await using (var part = new FileStream(temporary, fileOptions))
            {
                using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                var remaining = length;
                while (remaining > 0)
                {
                    var read = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
                    if (read == 0) throw new StorageException(StorageFailureKind.IntegrityMismatch, "The upload ended before its declared length.");
                    await part.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    hash.AppendData(buffer, 0, read);
                    md5.AppendData(buffer, 0, read);
                    remaining -= read;
                }
                return new PreparedPart(number, temporary, length, md5.GetHashAndReset());
            }
        }
        catch { File.Delete(temporary); throw; }
    }

    private async Task UploadBatchAsync(IReadOnlyList<PreparedPart> batch, List<UploadedPart> parts, CancellationToken cancellationToken)
    {
        var numbers = batch.Select(part => part.Number).ToArray();
        var digests = batch.ToDictionary(part => part.Number, part => Convert.ToBase64String(part.Digest));
        var grants = (await GrantPartsAsync(numbers, digests, cancellationToken)).ToDictionary(grant => grant.PartNumber, grant => grant.Url);
        foreach (var part in batch)
        {
            var url = grants[part.Number];
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await using var content = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    using var body = new StreamContent(content);
                    body.Headers.ContentLength = part.Length;
                    body.Headers.ContentMD5 = part.Digest;
                    using var response = await SendRemoteAsync(new HttpRequestMessage(HttpMethod.Put, url) { Content = body }, cancellationToken);
                    var etag = response.Headers.ETag?.ToString()
                        ?? throw new StorageException(StorageFailureKind.Io, "S3 did not acknowledge the uploaded part.");
                    parts.Add(new UploadedPart(part.Number, etag, digests[part.Number]));
                    break;
                }
                catch (StorageException error) when (error.Kind == StorageFailureKind.AccessDenied && attempt == 0)
                {
                    url = (await GrantPartsAsync([part.Number], new Dictionary<int, string> { [part.Number] = digests[part.Number] }, cancellationToken))[0].Url;
                }
            }
        }
    }

    private async Task<StorageVerificationResult> ReadBackAsync(StorageObjectKey key, StorageVerificationExpectation expected, long sizeBytes,
        CancellationToken cancellationToken)
    {
        var location = new StorageLocation(Id, key);
        var grant = await SendBackendAsync<TaskStorageObjectReadGrantResponse>(HttpMethod.Post, "object/read", null, key, cancellationToken);
        HttpResponseMessage? response = null;
        Stream? content = null;
        try
        {
            response = await _remote.SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(grant.Url)), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new StorageException(StorageFailureKind.Io, "The storage target refused the read-back.",
                    new HttpRequestException($"Read-back failed with {(int)response.StatusCode}."));
            content = await response.Content.ReadAsStreamAsync(cancellationToken);
            var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
            return new(location, actual == expected.Checksum.Hex ? StorageVerificationStatus.Verified : StorageVerificationStatus.ChecksumMismatch,
                StorageVerificationMethod.ReadBack, sizeBytes, null);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new StorageException(StorageFailureKind.NetworkUnavailable, "The storage target became unreachable during read-back.", error);
        }
        finally
        {
            if (content is not null) await content.DisposeAsync();
            response?.Dispose();
        }
    }

    private static string? ComputeMultipartETag(IReadOnlyList<UploadedPart> parts)
    {
        if (parts.Count == 0 || parts.Any(part => part.DigestBase64 is null)) return null;
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        foreach (var part in parts.OrderBy(part => part.Number))
            md5.AppendData(Convert.FromBase64String(part.DigestBase64!));
        return Convert.ToHexStringLower(md5.GetHashAndReset()) + "-" + parts.Count.ToString(CultureInfo.InvariantCulture);
    }

    private static string Normalize(string etag) => etag.Trim().Trim('"');
    internal static string SerializeCheckpoint(string uploadId, IReadOnlyList<UploadedPart> parts, long offset) =>
        JsonSerializer.Serialize(new PresignedMultipartState(uploadId,
            parts.Select(part => new PresignedPartState(part.Number, part.ETag, part.DigestBase64)).ToArray(), offset), StateJson);

    internal static PresignedMultipartState? ParseCheckpoint(string state)
    {
        try { return JsonSerializer.Deserialize<PresignedMultipartState>(state, StateJson); }
        catch (JsonException) { return null; }
    }
    private static async Task<long> ConsumeAsync(Stream content, IncrementalHash hash, UploadedPart part, byte[] buffer, long length,
        CancellationToken cancellationToken)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        long consumed = 0;
        while (consumed < length)
        {
            var read = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - consumed)), cancellationToken);
            if (read == 0) throw new StorageException(StorageFailureKind.IntegrityMismatch, "The upload ended before its declared length.");
            hash.AppendData(buffer, 0, read);
            md5.AppendData(buffer, 0, read);
            consumed += read;
        }
        if (part.DigestBase64 is null || !CryptographicOperations.FixedTimeEquals(md5.GetHashAndReset(), Convert.FromBase64String(part.DigestBase64)))
            throw new StorageException(StorageFailureKind.IntegrityMismatch, "A resumed part no longer matches its recorded digest.");
        return consumed;
    }

    private List<UploadedPart> ResumedParts(PresignedMultipartState? resumed, string uploadId)
    {
        if (resumed is null || resumed.UploadId != uploadId || resumed.Parts is null) return [];
        var parts = ToUploadedParts(resumed.Parts);
        if (parts.Count > _partCount || resumed.Offset != OffsetAfter(parts.Count)) return [];
        return parts;
    }

    private static List<UploadedPart> ToUploadedParts(IReadOnlyList<PresignedPartState> saved)
    {
        var parts = saved.Select(part => new UploadedPart(part.Number, part.ETag, part.DigestBase64)).ToList();
        return parts.Select(part => part.Number).SequenceEqual(Enumerable.Range(1, parts.Count)) ? parts : [];
    }

    private long OffsetAfter(int partCount) => partCount >= _partCount
        ? _expectedLength
        : Math.Min(partCount * _partSizeBytes, _expectedLength);

    private static PresignedMultipartState? ParseState(string? state)
    {
        if (state is null) return null;
        try { return JsonSerializer.Deserialize<PresignedMultipartState>(state, StateJson); }
        catch (JsonException) { return null; }
    }

    internal sealed record UploadedPart(int Number, string ETag, string? DigestBase64);

    internal sealed record PresignedMultipartState(
        [property: JsonPropertyName("u")] string UploadId,
        [property: JsonPropertyName("p")] IReadOnlyList<PresignedPartState>? Parts,
        [property: JsonPropertyName("o")] long Offset);

    internal sealed record PresignedPartState(
        [property: JsonPropertyName("n")] int Number,
        [property: JsonPropertyName("e")] string ETag,
        [property: JsonPropertyName("d")] string? DigestBase64);

    private async Task<TaskStorageObjectHeadResponse> HeadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
        await SendBackendAsync<TaskStorageObjectHeadResponse>(HttpMethod.Post, "object/head", null, key, cancellationToken);

    private async Task AbortQuietlyAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await SendBackendAsync(HttpMethod.Post, "multipart/abort", JsonContent.Create(new TaskStorageMultipartAbortRequest(_uploadId!)), _key, timeout.Token); }
        catch (Exception error) when (error is StorageException or OperationCanceledException) { }
    }

    private async Task<T> SendBackendAsync<T>(HttpMethod method, string relativePath, HttpContent? content, StorageObjectKey? key,
        CancellationToken cancellationToken)
    {
        using var response = await SendBackendCoreAsync(method, relativePath, content, key, cancellationToken);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(JsonSerializerOptions.Web, cancellationToken)
                ?? throw new StorageException(StorageFailureKind.Io, "The backend returned an empty storage grant.");
        }
        catch (JsonException exception)
        {
            throw new StorageException(StorageFailureKind.Io, "The backend returned an invalid storage grant.", exception);
        }
    }

    private string SerializeState(IReadOnlyList<UploadedPart> parts) =>
        JsonSerializer.Serialize(new PresignedMultipartState(_uploadId!,
            parts.Select(part => new PresignedPartState(part.Number, part.ETag, part.DigestBase64)).ToArray(), OffsetAfter(parts.Count)), StateJson);

    private async Task SendBackendAsync(HttpMethod method, string relativePath, HttpContent? content, StorageObjectKey? key,
        CancellationToken cancellationToken)
    {
        using var response = await SendBackendCoreAsync(method, relativePath, content, key, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendBackendCoreAsync(HttpMethod method, string relativePath, HttpContent? content,
        StorageObjectKey? key, CancellationToken cancellationToken)
    {
        var identity = await identities.LoadAsync(cancellationToken)
            ?? throw new StorageException(StorageFailureKind.AccessDenied, "The agent identity is unavailable.");
        using var request = new HttpRequestMessage(method, new Uri(endpoint.BaseUri, $"{storageBasePath}/{relativePath}")) { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
        request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
        request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        if (destinationId is { } destination)
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, destination.ToString("D"));
        if (key is not null) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The platform is unreachable.", exception); }
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new StorageException(status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.Conflict => StorageFailureKind.AccessDenied,
            HttpStatusCode.NotFound => StorageFailureKind.NotFound,
            HttpStatusCode.PreconditionFailed => StorageFailureKind.AlreadyExists,
            HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => StorageFailureKind.NetworkUnavailable,
            _ => StorageFailureKind.Io
        }, $"The platform refused the storage grant ({status}).");
    }

    private async Task<HttpResponseMessage> SendRemoteAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try { response = await _remote.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The storage target is unreachable.", exception); }
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new StorageException(status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => StorageFailureKind.AccessDenied,
            HttpStatusCode.NotFound => StorageFailureKind.NotFound,
            HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict => StorageFailureKind.AlreadyExists,
            HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => StorageFailureKind.NetworkUnavailable,
            _ => StorageFailureKind.Io
        }, "The storage target refused the upload.");
    }
}
