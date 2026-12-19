using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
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
    Guid attemptId,
    Guid lease,
    Guid connectionId) : IStorageProvider
{
    private const int PartBatchSize = 10;

    private string? _uploadId;
    private StorageObjectKey? _key;
    private long _partSizeBytes;
    private int _partCount;
    private long _expectedLength;
    private ContentChecksum? _expectedChecksum;
    private string? _completedETag;

    public StorageProviderId Id { get; } = new("s3");

    public StorageTopology Topology => StorageTopology.AgentDirect;

    public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.Multipart]);

    public async Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
        IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (options.Overwrite != StorageOverwritePolicy.Fail || options.ExpectedLength is not > 0 || options.ExpectedChecksum is null)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "A bounded, checksummed backup upload is required.");
        if (options.Checkpoint is not null)
            throw new StorageException(StorageFailureKind.NotSupported, "Resuming a presigned S3 upload is not supported by this agent version.");

        _expectedLength = options.ExpectedLength.Value;
        _key = key;
        _expectedChecksum = options.ExpectedChecksum;
        var start = await StartAsync(key, cancellationToken);
        _uploadId = start.UploadId;
        _partSizeBytes = start.PartSizeBytes;
        _partCount = start.PartCount;

        var completed = false;
        var parts = new List<TaskStorageCompletedPart>();
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            try
            {
                long total = 0;
                for (var batchStart = 1; batchStart <= _partCount; batchStart += PartBatchSize)
                {
                    var numbers = Enumerable.Range(batchStart, Math.Min(PartBatchSize, _partCount - batchStart + 1)).ToArray();
                    var granted = await GrantPartsAsync(numbers, cancellationToken);
                    foreach (var number in numbers)
                    {
                        var url = granted.Single(part => part.PartNumber == number).Url;
                        var remaining = Math.Min(_partSizeBytes, _expectedLength - total);
                        var temporary = Path.Combine(Path.GetTempPath(), $"bp-s3-{Guid.NewGuid():N}.part");
                        var fileOptions = new FileStreamOptions
                        {
                            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
                            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan
                        };
                        if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                        await using var part = new FileStream(temporary, fileOptions);
                        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                        while (remaining > 0)
                        {
                            var read = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
                            if (read == 0) throw new StorageException(StorageFailureKind.IntegrityMismatch, "The upload ended before its declared length.");
                            await part.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            hash.AppendData(buffer, 0, read);
                            md5.AppendData(buffer, 0, read);
                            total += read;
                            remaining -= read;
                        }
                        part.Position = 0;
                        using var body = new StreamContent(part);
                        body.Headers.ContentLength = part.Length;
                        body.Headers.ContentMD5 = md5.GetHashAndReset();
                        using var response = await SendRemoteAsync(new HttpRequestMessage(HttpMethod.Put, url) { Content = body }, cancellationToken);
                        var etag = response.Headers.ETag?.ToString();
                        if (string.IsNullOrWhiteSpace(etag))
                            throw new StorageException(StorageFailureKind.Io, "S3 did not acknowledge the uploaded part.");
                        parts.Add(new TaskStorageCompletedPart(number, etag));
                        progress?.Report(total);
                    }
                }
                if (await content.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) != 0
                    || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(_expectedChecksum.Hex)))
                    throw new StorageException(StorageFailureKind.IntegrityMismatch, "The upload did not match the expected content.");
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }

            var result = await SendBackendAsync<TaskStorageMultipartCompleteResponse>(HttpMethod.Post, "multipart/complete",
                JsonContent.Create(new TaskStorageMultipartCompleteRequest(_uploadId, parts)), key, cancellationToken);
            if (result.Key != key.Value || result.SizeBytes != _expectedLength)
                throw new StorageException(StorageFailureKind.IntegrityMismatch, "The completed object does not match the upload.");
            completed = true;
            _completedETag = result.ETag;
            return new StorageObjectMetadata(new(Id, key), result.SizeBytes, _expectedChecksum, result.LastModifiedUtc);
        }
        catch
        {
            if (!completed && _uploadId is not null) await AbortQuietlyAsync();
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
        if (_completedETag is { } completed && head.ETag is { } etag && completed.Trim('"') != etag.Trim('"'))
            return new(location, StorageVerificationStatus.ChecksumMismatch, StorageVerificationMethod.SizeOnly, head.SizeBytes, null);
        return new(location, StorageVerificationStatus.Verified, StorageVerificationMethod.SizeOnly, head.SizeBytes, null);
    }

    public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
        throw new StorageException(StorageFailureKind.NotSupported, "Backup cleanup of S3 objects is server owned.");

    public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
        throw new StorageException(StorageFailureKind.NotSupported, "A backup grant cannot read the stored object.");

    public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
        throw new StorageException(StorageFailureKind.NotSupported, "S3 enumeration is not available through this provider.");

    public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken)
    {
        if (_uploadId is null)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "There is no multipart upload to abort.");
        await SendBackendAsync(HttpMethod.Post, "multipart/abort", JsonContent.Create(new TaskStorageMultipartAbortRequest(_uploadId)),
            key, cancellationToken);
    }

    private async Task<TaskStorageMultipartStartResponse> StartAsync(StorageObjectKey key, CancellationToken cancellationToken)
    {
        var start = await SendBackendAsync<TaskStorageMultipartStartResponse>(HttpMethod.Post, "intent",
            JsonContent.Create(new TaskStorageVerifyRequest(_expectedLength, _expectedChecksum!.Hex)), key, cancellationToken);
        if (start.Key != key.Value || string.IsNullOrWhiteSpace(start.UploadId) || start.PartSizeBytes <= 0 || start.PartCount <= 0)
            throw new StorageException(StorageFailureKind.Io, "The backend returned an invalid multipart grant.");
        return start;
    }

    private async Task<IReadOnlyList<TaskStoragePartGrant>> GrantPartsAsync(IReadOnlyList<int> numbers, CancellationToken cancellationToken)
    {
        var granted = await SendBackendAsync<TaskStoragePartGrantResponse>(HttpMethod.Post, "multipart/parts",
            JsonContent.Create(new TaskStoragePartGrantRequest(_uploadId!, numbers)), _key, cancellationToken);
        if (granted.Parts.Count != numbers.Count || numbers.Any(number => granted.Parts.All(part => part.PartNumber != number)))
            throw new StorageException(StorageFailureKind.Io, "The backend did not grant every requested part.");
        return granted.Parts;
    }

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
        using var request = new HttpRequestMessage(method, new Uri(endpoint.BaseUri, $"api/agent/tasks/{attemptId:D}/storage/{relativePath}")) { Content = content };
        request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
        request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
        request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
        request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, connectionId.ToString("D"));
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
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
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
