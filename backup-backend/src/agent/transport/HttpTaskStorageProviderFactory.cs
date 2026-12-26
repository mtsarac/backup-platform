using System.Net;
using System.Buffers;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using BackupPlatform.StorageProviders.GoogleDrive;
using BackupPlatform.StorageProviders.Sftp;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Smb;

namespace BackupPlatform.Agent.Transport;

public sealed class HttpTaskStorageProviderFactory(
    HttpClient http,
    AgentBackendEndpoint endpoint,
    IAgentCredentialStore identities,
    string? stagingDirectory = null, IWindowsNetworkSession? windowsSession = null, SftpNetworkOptions? sftpNetwork = null,
    TimeProvider? time = null, HttpClient? storageHttp = null) : ITaskStorageProviderFactory
{
    private readonly string? _stagingDirectory = stagingDirectory ?? Path.Combine(Path.GetTempPath(), "backup-platform-staging");
    private readonly HttpClient _storageHttp = storageHttp ?? http;

    public IStorageProvider CreateBackup(BackupTaskSnapshot task, BackupDestinationContract destination)
    {
        if (destination.Direct && AgentStorageProviders.External(destination.StorageProvider) && destination.StorageConnectionId is { } connectionId)
        {
            return new DirectTaskStorageProvider(http, _storageHttp, endpoint, identities, task.AttemptId, task.LeaseToken,
                connectionId, task.TenantId, destination.StorageProvider, _stagingDirectory, null, windowsSession, sftpNetwork: sftpNetwork, time: time);
        }
        if (destination.StorageProvider == AgentStorageProviders.Central)
            return new CentralUploadProvider(http, endpoint, identities, task.AttemptId, task.LeaseToken, task.ResumeTransfer);
        return new Provider(http, endpoint, identities,
            $"api/agent/tasks/{task.AttemptId:D}/storage", task.LeaseToken, null, destination.StorageProvider, destination.StorageConnectionId);
    }

    public IStorageProvider CreateRestore(RestoreTaskSnapshot task, RestoreTaskPart part)
    {
        if (part.Source.Access == "CentralStorage" && part.Source.StorageProvider == AgentStorageProviders.Central)
            return new CentralDownloadProvider(http, endpoint, identities, task.AttemptId, task.LeaseToken, new(task.OperationId, part.ArtifactId), part.Source.StorageKey);
        if (part.Source.Access == "AgentDirect" && AgentStorageProviders.External(part.Source.StorageProvider) && Guid.TryParse(part.Source.StorageTarget, out var connectionId))
        {
            return new DirectTaskStorageProvider(http, _storageHttp, endpoint, identities, task.AttemptId, task.LeaseToken,
                connectionId, task.TenantId, part.Source.StorageProvider, _stagingDirectory, new(task.OperationId, part.ArtifactId), windowsSession, sftpNetwork: sftpNetwork, time: time);
        }
        return new Provider(http, endpoint, identities,
            $"api/agent/restore-tasks/{task.AttemptId:D}/storage", task.LeaseToken, task.OperationId, part.Source.StorageProvider, null);
    }

    public IStorageProvider CreateScoped(DirectStorageScope scope) =>
        new DirectTaskStorageProvider(http, _storageHttp, endpoint, identities, Guid.Empty, scope.LeaseToken, scope.ConnectionId, scope.TenantId,
            scope.ProviderType, _stagingDirectory, null, windowsSession, scope.AccessPath, sftpNetwork, time);

    private sealed record RestoreRead(Guid OperationId, Guid ArtifactId)
    {
        public void AddTo(HttpRequestMessage request)
        {
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.RestoreHeader, OperationId.ToString("D"));
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.ArtifactHeader, ArtifactId.ToString("D"));
        }
    }

    private sealed class CentralDownloadProvider(HttpClient http, AgentBackendEndpoint endpoint, IAgentCredentialStore identities,
        Guid attemptId, Guid lease, RestoreRead restoreRead, string objectKey) : IStorageProvider
    {
        public StorageProviderId Id { get; } = StorageProviderId.Central;
        public StorageTopology Topology => StorageTopology.BackendRelayed;
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read]);

        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A restore never writes to central storage.");

        public async Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            await GetMetadataAsync(key, cancellationToken).ConfigureAwait(false) is not null;

        public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            using var response = await SendAsync("metadata", key, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw await CentralUploadProvider.RefusalAsync(response, cancellationToken).ConfigureAwait(false);
            CentralUploadResponse? info;
            try { info = await response.Content.ReadFromJsonAsync<CentralUploadResponse>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false); }
            catch (JsonException) { info = null; }
            if (info is null || info.Key != key.Value || info.SizeBytes <= 0 || info.Checksum is not { Length: 64 })
                throw new StorageException(StorageFailureKind.Io, "The platform's answer about the stored copy is invalid.");
            return new StorageObjectMetadata(new StorageLocation(Id, key), info.SizeBytes, new ContentChecksum(ChecksumAlgorithm.Sha256, info.Checksum), DateTimeOffset.UtcNow);
        }

        public async Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken)
        {
            var location = new StorageLocation(Id, key);
            var stored = await GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
            if (stored is null) return new(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ServerSideChecksum, null, null);
            var status = stored.SizeBytes != expected.SizeBytes ? StorageVerificationStatus.SizeMismatch
                : stored.Checksum != expected.Checksum ? StorageVerificationStatus.ChecksumMismatch : StorageVerificationStatus.Verified;
            return new(location, status, StorageVerificationMethod.ServerSideChecksum, stored.SizeBytes, stored.Checksum);
        }

        public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var response = await SendAsync("content", key, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            try
            {
                if (response.StatusCode == HttpStatusCode.NotFound) throw new StorageException(StorageFailureKind.NotFound, "The stored copy does not exist.");
                if (!response.IsSuccessStatusCode) throw await CentralUploadProvider.RefusalAsync(response, cancellationToken).ConfigureAwait(false);
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                return new ResponseStream(stream, response);
            }
            catch { response.Dispose(); throw; }
        }

        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A restore never deletes central objects.");

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A restore never writes to central storage.");

        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "This storage cannot be enumerated.");

        private async Task<HttpResponseMessage> SendAsync(string operation, StorageObjectKey key, HttpCompletionOption completion, CancellationToken cancellationToken)
        {
            if (key.Value != objectKey) throw new StorageException(StorageFailureKind.AccessDenied, "The restore may only read the object it was given.");
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new StorageException(StorageFailureKind.AccessDenied, "The agent identity is unavailable.");
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint.BaseUri, $"api/agent/restore-tasks/{attemptId:D}/central/{operation}"));
            request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
            restoreRead.AddTo(request);
            try { return await http.SendAsync(request, completion, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The platform is unreachable.", exception); }
        }
    }

    private sealed class CentralUploadProvider(HttpClient http, AgentBackendEndpoint endpoint, IAgentCredentialStore identities, Guid attemptId, Guid lease, bool resumeTransfer) : IStorageProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CentralUploadResponse> _stored = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _attempted = new(StringComparer.Ordinal);

        public StorageProviderId Id { get; } = StorageProviderId.Central;
        public StorageTopology Topology => StorageTopology.BackendRelayed;
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.ServerSideChecksum, StorageCapabilityIds.Resume]);

        public async Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
            IProgress<long>? progress, CancellationToken cancellationToken)
        {
            if (options.Overwrite != StorageOverwritePolicy.Fail || options.ExpectedLength is not > 0 || options.ExpectedChecksum is null)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "A bounded central upload is required.");
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new StorageException(StorageFailureKind.AccessDenied, "The agent identity is unavailable.");
            var offset = 0L;
            var uri = new Uri(endpoint.BaseUri, $"api/agent/tasks/{attemptId:D}/central-upload");
            if (resumeTransfer || options.Checkpoint is not null || !_attempted.TryAdd(key.Value, 0))
            {
                using var statusRequest = new HttpRequestMessage(HttpMethod.Get, uri);
                statusRequest.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
                statusRequest.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
                statusRequest.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
                statusRequest.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
                HttpResponseMessage statusResponse;
                try { statusResponse = await http.SendAsync(statusRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); }
                catch (Exception exception) when (exception is HttpRequestException or IOException)
                { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The platform is unreachable.", exception); }
                using (statusResponse)
                {
                    if (!statusResponse.IsSuccessStatusCode) throw await RefusalAsync(statusResponse, cancellationToken).ConfigureAwait(false);
                    CentralUploadStatusResponse? status;
                    try { status = await statusResponse.Content.ReadFromJsonAsync<CentralUploadStatusResponse>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false); }
                    catch (JsonException) { status = null; }
                    if (status is null || status.Key != key.Value || status.OffsetBytes < 0 || status.OffsetBytes > options.ExpectedLength.Value)
                        throw new StorageException(StorageFailureKind.Io, "The platform's answer to the upload is invalid.");
                    if (status.Published)
                    {
                        if (status.SizeBytes != options.ExpectedLength || status.Checksum is not { Length: 64 })
                            throw new StorageException(StorageFailureKind.Io, "The platform's answer to the upload is invalid.");
                        var published = new CentralUploadResponse(key.Value, status.SizeBytes.Value, status.Checksum);
                        _stored[key.Value] = published;
                        progress?.Report(published.SizeBytes);
                        return Metadata(key, published);
                    }
                    offset = Math.Min(status.OffsetBytes, options.ExpectedLength.Value - 1);
                }
            }
            _attempted.TryAdd(key.Value, 0);
            if (offset > 0)
            {
                if (!content.CanSeek) throw new StorageException(StorageFailureKind.InvalidConfiguration, "The upload source cannot resume.");
                content.Seek(offset, SeekOrigin.Begin);
            }
            if (options.RecordCheckpointAsync is { } record)
                await record(new StorageTransferCheckpoint(offset, null), cancellationToken).ConfigureAwait(false);
            var remaining = options.ExpectedLength.Value - offset;
            using var body = new BorrowedUploadContent(content, remaining);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentLength = remaining;
            if (offset > 0) body.Headers.ContentRange = new ContentRangeHeaderValue(offset, options.ExpectedLength.Value - 1, options.ExpectedLength.Value);
            using var request = new HttpRequestMessage(HttpMethod.Put, uri) { Content = body };
            request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.ChecksumHeader, options.ExpectedChecksum.Hex);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The platform is unreachable.", exception); }
            using (response)
            {
                if (!response.IsSuccessStatusCode) throw await RefusalAsync(response, cancellationToken).ConfigureAwait(false);
                CentralUploadResponse? stored;
                try { stored = await response.Content.ReadFromJsonAsync<CentralUploadResponse>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false); }
                catch (JsonException) { stored = null; }
                if (stored is null || stored.Key != key.Value || stored.SizeBytes <= 0 || stored.Checksum is not { Length: 64 })
                    throw new StorageException(StorageFailureKind.Io, "The platform's answer to the upload is invalid.");
                _stored[key.Value] = stored;
                progress?.Report(stored.SizeBytes);
                return Metadata(key, stored);
            }
        }

        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) => Task.FromResult(_stored.ContainsKey(key.Value));

        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            Task.FromResult(_stored.TryGetValue(key.Value, out var stored) ? Metadata(key, stored) : null);

        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken)
        {
            var location = new StorageLocation(Id, key);
            if (!_stored.TryGetValue(key.Value, out var stored))
                return Task.FromResult(new StorageVerificationResult(location, StorageVerificationStatus.Missing, StorageVerificationMethod.ServerSideChecksum, null, null));
            var actual = new ContentChecksum(ChecksumAlgorithm.Sha256, stored.Checksum);
            var status = stored.SizeBytes != expected.SizeBytes ? StorageVerificationStatus.SizeMismatch
                : actual != expected.Checksum ? StorageVerificationStatus.ChecksumMismatch : StorageVerificationStatus.Verified;
            return Task.FromResult(new StorageVerificationResult(location, status, StorageVerificationMethod.ServerSideChecksum, stored.SizeBytes, actual));
        }

        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "The platform removes central objects itself.");

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) => Task.CompletedTask;

        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "This storage cannot be enumerated.");

        private StorageObjectMetadata Metadata(StorageObjectKey key, CentralUploadResponse stored) =>
            new(new StorageLocation(Id, key), stored.SizeBytes, new ContentChecksum(ChecksumAlgorithm.Sha256, stored.Checksum), DateTimeOffset.UtcNow);

        internal static async Task<StorageException> RefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            string? error = null;
            try { error = (await response.Content.ReadFromJsonAsync<AgentApiError>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false))?.Error; }
            catch (Exception exception) when (exception is JsonException or NotSupportedException) { }
            return error switch
            {
                CentralUploadErrors.QuotaExceeded => new(StorageFailureKind.QuotaExceeded, "The storage package of this account does not have room for this backup."),
                CentralUploadErrors.InsufficientSpace => new(StorageFailureKind.InsufficientSpace, "The platform central storage does not have enough free space for this backup."),
                CentralUploadErrors.IntegrityMismatch => new(StorageFailureKind.IntegrityMismatch, "The platform received different content than was sent."),
                CentralUploadErrors.UnusableName => new(StorageFailureKind.InvalidConfiguration, "Central storage cannot use the name of this backup, so it can never be uploaded."),
                CentralUploadErrors.ScopeNotConfigured => new(StorageFailureKind.ScopeNotConfigured, "Central storage has no folder scope configured for this tenant. The platform administrator must fix the central storage setting."),
                CentralUploadErrors.UploadInProgress or CentralUploadErrors.Unavailable or CentralUploadErrors.Incomplete or CentralUploadErrors.OffsetMismatch => new(StorageFailureKind.NetworkUnavailable, "The platform cannot take the upload right now."),
                _ when response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Conflict =>
                    new(StorageFailureKind.AccessDenied, "The platform refused the upload."),
                _ when (int)response.StatusCode >= 500 => new(StorageFailureKind.NetworkUnavailable, "The platform cannot take the upload right now."),
                _ => new(StorageFailureKind.Io, "The platform rejected the upload.")
            };
        }
    }

    private sealed class Provider(HttpClient http, AgentBackendEndpoint endpoint, IAgentCredentialStore identities,
        string path, Guid lease, Guid? restore, string providerType, Guid? destination) : IStorageProvider
    {
        public StorageProviderId Id { get; } = new(providerType);
        public StorageTopology Topology => StorageTopology.BackendRelayed;
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read, StorageCapabilityIds.Delete,
            StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.VerifyAbsence]);

        public async Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
            IProgress<long>? progress, CancellationToken cancellationToken)
        {
            if (restore is not null || options.Overwrite != StorageOverwritePolicy.Fail || options.ExpectedLength is not > 0 || options.ExpectedChecksum is null)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "A bounded verified backup upload is required.");
            using var body = new BorrowedUploadContent(content, options.ExpectedLength.Value);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentLength = options.ExpectedLength;
            using var response = await SendAsync(HttpMethod.Put, "content", key, body, options.ExpectedChecksum.Hex, cancellationToken).ConfigureAwait(false);
            var result = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
            progress?.Report(result.SizeBytes);
            return Metadata(key, result);
        }

        public async Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            await GetMetadataAsync(key, cancellationToken).ConfigureAwait(false) is not null;

        public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            using var response = await SendAsync(HttpMethod.Get, "metadata", key, null, null, cancellationToken).ConfigureAwait(false);
            var result = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
            return result.Exists ? Metadata(key, result) : null;
        }

        public async Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken)
        {
            using var content = JsonContent.Create(new TaskStorageVerifyRequest(expected.SizeBytes, expected.Checksum.Hex), options: JsonSerializerOptions.Web);
            using var response = await SendAsync(HttpMethod.Post, "verify", key, content, null, cancellationToken).ConfigureAwait(false);
            var result = await ReadAsync(response, cancellationToken).ConfigureAwait(false);
            if (!Enum.TryParse<StorageVerificationStatus>(result.VerificationStatus, out var status)
                || !Enum.TryParse<StorageVerificationMethod>(result.VerificationMethod, out var method))
                throw new StorageException(StorageFailureKind.Io, "The storage relay response is invalid.");
            return new(new StorageLocation(Id, key), status, method, result.Exists ? result.SizeBytes : null, Checksum(result.Checksum));
        }

        public async Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            using var response = await SendAsync(HttpMethod.Delete, "content", key, null, null, cancellationToken).ConfigureAwait(false);
            return (await ReadAsync(response, cancellationToken).ConfigureAwait(false)).Exists;
        }

        public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var response = await SendAsync(HttpMethod.Get, "content", key, null, null, cancellationToken).ConfigureAwait(false);
            try
            {
                await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                return new ResponseStream(stream, response);
            }
            catch { response.Dispose(); throw; }
        }

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) => Task.CompletedTask;

        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "This storage cannot be enumerated.");

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string operation, StorageObjectKey key,
            HttpContent? content, string? checksum, CancellationToken cancellationToken)
        {
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (identity is null || lease == Guid.Empty)
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage task identity is unavailable.");
            using var request = new HttpRequestMessage(method, new Uri(endpoint.BaseUri, $"{path}/{operation}")) { Content = content };
            request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
            if (checksum is not null) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.ChecksumHeader, checksum);
            if (restore is { } operationId) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.RestoreHeader, operationId.ToString("D"));
            if (destination is { } destinationId) request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, destinationId.ToString("D"));
            try { return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            { throw new StorageException(StorageFailureKind.Io, "The storage relay is unavailable."); }
        }

        private static async Task<TaskStorageResponse> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
            try
            {
                return await response.Content.ReadFromJsonAsync<TaskStorageResponse>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false)
                    ?? throw new StorageException(StorageFailureKind.Io, "The storage relay response is invalid.");
            }
            catch (JsonException) { throw new StorageException(StorageFailureKind.Io, "The storage relay response is invalid."); }
        }

        private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            if (response.IsSuccessStatusCode) return;
            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                var failure = await response.Content.ReadFromJsonAsync<TaskStorageResponse>(JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
                if (Enum.TryParse<StorageFailureKind>(failure?.FailureKind, out var kind))
                    throw new StorageException(kind, "The storage operation failed.", objectMayRemain: failure!.ObjectMayRemain,
                        remainingObjectKey: failure.RemainingObjectKey is { } key ? new StorageObjectKey(key) : null);
            }
            throw new StorageException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Conflict
                ? StorageFailureKind.AccessDenied : StorageFailureKind.Io, "The storage relay rejected the operation.");
        }

        private StorageObjectMetadata Metadata(StorageObjectKey key, TaskStorageResponse value) =>
            new(new StorageLocation(Id, key), value.SizeBytes, Checksum(value.Checksum), value.LastModifiedUtc);
        private static ContentChecksum? Checksum(string? value) => value is null ? null : new(ChecksumAlgorithm.Sha256, value);
    }

    private sealed class ResponseStream(Stream stream, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => stream.ReadAsync(buffer, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { stream.Dispose(); response.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await stream.DisposeAsync().ConfigureAwait(false); response.Dispose(); GC.SuppressFinalize(this); }
    }

    private sealed class BorrowedUploadContent(Stream source, long length) : HttpContent
    {
        protected override bool TryComputeLength(out long computedLength) { computedLength = length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => source.CopyToAsync(stream, 64 * 1024);
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken) =>
            source.CopyToAsync(stream, 64 * 1024, cancellationToken);
    }

    private sealed class DirectTaskStorageProvider(
        HttpClient http, HttpClient storageHttp, AgentBackendEndpoint endpoint, IAgentCredentialStore identities,
        Guid attemptId, Guid lease, Guid connectionId, Guid tenantId, string providerType,
        string? stagingDirectory, RestoreRead? restoreRead, IWindowsNetworkSession? windowsSession, string? scopedAccessPath = null, SftpNetworkOptions? sftpNetwork = null, TimeProvider? time = null) : IStorageProvider, IScopedDriveRecordSource
    {
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private IStorageProvider? _targetProvider;
        private InMemoryGoogleDriveFileCatalog? _scopedCatalog;
        private string? _cachedAccessToken;
        private DateTimeOffset _accessTokenExpiresAt = DateTimeOffset.MinValue;

        public StorageProviderId Id => _targetProvider?.Id ?? new(providerType);
        public StorageTopology Topology => StorageTopology.AgentDirect;
        public StorageCapabilities Capabilities => _targetProvider?.Capabilities ?? new([
            StorageCapabilityIds.Read, StorageCapabilityIds.Delete, StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.VerifyAbsence]);

        public async Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
            IProgress<long>? progress, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            if (scopedAccessPath is null && restoreRead is null && target is not PresignedS3StorageProvider)
                await RecordIntentAsync(key, options, cancellationToken).ConfigureAwait(false);
            return await target.PutAsync(key, content, options, progress, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            return await target.ExistsAsync(key, cancellationToken).ConfigureAwait(false);
        }

        public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            return await target.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        }

        public async Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            return await target.VerifyAsync(key, expected, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            return await target.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }

        public async Task<TaskStorageCatalogRecord?> FindRecordAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            if (_scopedCatalog is null)
            {
                return null;
            }
            var record = await _scopedCatalog.FindAsync(tenantId, connectionId, key.Value, cancellationToken).ConfigureAwait(false);
            return record is null ? null : new TaskStorageCatalogRecord(record.FileId, record.ParentFolderId, record.FileName, record.SizeBytes, record.Checksum, record.Md5Checksum);
        }

        public async Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            await target.AbortTransferAsync(key, providerState, cancellationToken).ConfigureAwait(false);
        }

        public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            return await target.OpenReadAsync(key, cancellationToken).ConfigureAwait(false);
        }

        public async IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var target = await GetProviderAsync(cancellationToken).ConfigureAwait(false);
            await foreach (var entry in target.EnumerateAsync(prefix, modifiedBefore, cancellationToken).ConfigureAwait(false))
                yield return entry;
        }

        private async ValueTask<IStorageProvider> GetProviderAsync(CancellationToken cancellationToken)
        {
            if (_targetProvider is not null) return _targetProvider;
            await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_targetProvider is not null) return _targetProvider;
                var access = await FetchAccessAsync(cancellationToken).ConfigureAwait(false);
                if (Uri.TryCreate(access.GetUrl, UriKind.Absolute, out _) && Uri.TryCreate(access.HeadUrl, UriKind.Absolute, out _))
                {
                    var grant = new ExpiringAccessCredential(FetchAccessAsync, time ?? TimeProvider.System, access);
                    _targetProvider = new PresignedS3ReadProvider(storageHttp, grant);
                    return _targetProvider;
                }
                if (access.GetUrl is not null || access.HeadUrl is not null)
                    throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage read grant is invalid.");
                if (access.DeleteUrl is { Length: > 0 } deleteUrl && Uri.TryCreate(deleteUrl, UriKind.Absolute, out var deleteUri))
                {
                    _targetProvider = new PresignedS3DeleteProvider(storageHttp, deleteUri);
                    return _targetProvider;
                }
                if (access.DeleteUrl is not null)
                    throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage delete grant is invalid.");
                if (access.ProviderType == AgentStorageProviders.S3 && scopedAccessPath is not null)
                {
                    var basePath = scopedAccessPath.EndsWith("/access", StringComparison.Ordinal)
                        ? scopedAccessPath[..^"/access".Length] : scopedAccessPath;
                    _targetProvider = new PresignedS3StorageProvider(http, endpoint, identities, basePath, lease, connectionId, ownsUploadCleanup: true, remoteHttp: storageHttp, stagingDirectory: stagingDirectory);
                    return _targetProvider;
                }
                if (access.ProviderType == AgentStorageProviders.S3 && restoreRead is null && scopedAccessPath is null)
                {
                    _targetProvider = new PresignedS3StorageProvider(http, endpoint, identities, $"api/agent/tasks/{attemptId:D}/storage", lease, connectionId, ownsUploadCleanup: false, remoteHttp: storageHttp, stagingDirectory: stagingDirectory);
                    return _targetProvider;
                }
                if (access.ProviderType == AgentStorageProviders.Smb)
                {
                    var config = access.Configuration ?? throw new StorageException(StorageFailureKind.InvalidConfiguration, "Missing network storage configuration.");
                    var scope = RunScope(access.Path, tenantId, connectionId);
                    var credential = new ExpiringAccessCredential(FetchAccessAsync, time ?? TimeProvider.System, access);
                    _targetProvider = new SmbStorageProvider(new(config["host"], config["share"], tenantId, connectionId, scope),
                        async token =>
                        {
                            var grant = await credential.GetAsync(token).ConfigureAwait(false);
                            return new SmbCredential(grant.Username ?? "", grant.Password ?? "", grant.Domain);
                        }, windowsSession);
                    return _targetProvider;
                }
                if (access.ProviderType == AgentStorageProviders.Sftp)
                {
                    if (string.IsNullOrWhiteSpace(access.RemoteBaseDirectory))
                        throw new StorageException(StorageFailureKind.InvalidConfiguration, "Missing SFTP remote base directory.");
                    if (access.AuthenticationType is not (SftpConfiguration.AuthTypePassword or SftpConfiguration.AuthTypePrivateKey))
                        throw new StorageException(StorageFailureKind.InvalidConfiguration, $"Unsupported SFTP authentication type '{access.AuthenticationType}'.");

                    var options = new SftpStorageOptions(
                        access.Host ?? throw new StorageException(StorageFailureKind.InvalidConfiguration, "Missing SFTP host."),
                        access.Port > 0 ? access.Port : 22,
                        access.Username ?? throw new StorageException(StorageFailureKind.InvalidConfiguration, "Missing SFTP username."),
                        access.AuthenticationType,
                        access.RemoteBaseDirectory,
                        access.HostKeyFingerprint ?? throw new StorageException(StorageFailureKind.InvalidConfiguration, "Missing SFTP host key fingerprint."),
                        tenantId,
                        connectionId);
                    var credential = new SftpCredential(access.Password, access.PrivateKey, access.Passphrase);
                    _targetProvider = new SftpStorageProvider(options, _ => ValueTask.FromResult(credential), sftpNetwork);
                    return _targetProvider;
                }
                if (access.ProviderType == AgentStorageProviders.GoogleDrive)
                {
                    var options = new GoogleDriveStorageOptions(
                        tenantId,
                        connectionId,
                        folderId: access.FolderId,
                        stagingDirectory: stagingDirectory);
                    IGoogleDriveFileCatalog catalog = scopedAccessPath is null
                        ? new BackendGoogleDriveFileCatalog(http, endpoint, identities, attemptId, lease, connectionId, restoreRead)
                        : _scopedCatalog = new InMemoryGoogleDriveFileCatalog();
                    _targetProvider = GoogleDriveStorageProvider.CreateDirect(
                        http,
                        options,
                        async token =>
                        {
                            if (_cachedAccessToken is not null && DateTimeOffset.UtcNow < _accessTokenExpiresAt - TimeSpan.FromMinutes(2))
                            {
                                return _cachedAccessToken;
                            }
                            var refreshed = await FetchAccessAsync(token).ConfigureAwait(false);
                            return refreshed.AccessToken ?? throw new StorageException(StorageFailureKind.AuthenticationFailed, "No Google Drive access token returned.");
                        },
                        catalog: catalog,
                        stagingStore: !string.IsNullOrWhiteSpace(stagingDirectory) ? new AgentGoogleDriveStagingStore(stagingDirectory) : null);
                    return _targetProvider;
                }
                throw new StorageException(StorageFailureKind.NotSupported, $"Unsupported direct storage provider {access.ProviderType}.");
            }
            finally
            {
                _initLock.Release();
            }
        }

        private async Task RecordIntentAsync(StorageObjectKey key, StoragePutOptions options, CancellationToken cancellationToken)
        {
            if (restoreRead is not null || options.ExpectedLength is not > 0 || options.ExpectedChecksum is null)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "A bounded checksummed backup upload is required.");
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new StorageException(StorageFailureKind.AccessDenied, "The task identity is unavailable.");
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUri, $"api/agent/tasks/{attemptId:D}/storage/intent"))
            {
                Content = JsonContent.Create(new TaskStorageVerifyRequest(options.ExpectedLength.Value, options.ExpectedChecksum.Hex), options: JsonSerializerOptions.Web)
            };
            request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, connectionId.ToString("D"));
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.KeyHeader, key.Value);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The backend is unreachable.", exception); }
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    throw new StorageException(RefusalKind(response.StatusCode), "The backend refused the direct upload intent.");
            }
        }

        private static StorageFailureKind RefusalKind(HttpStatusCode status) =>
            status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError
                ? StorageFailureKind.NetworkUnavailable : StorageFailureKind.AccessDenied;

        private static IReadOnlyList<string> RunScope(string? path, Guid tenantId, Guid connectionId)
        {
            var root = $"tenants/{tenantId:N}/connections/{connectionId:N}";
            if (path is null || !path.StartsWith(root + "/", StringComparison.Ordinal))
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The SMB access grant has no run-scoped path.");
            return path[(root.Length + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        }

        private async Task<TaskStorageAccessResponse> FetchAccessAsync(CancellationToken cancellationToken)
        {
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (identity is null || lease == Guid.Empty)
                throw new StorageException(StorageFailureKind.AccessDenied, "The storage task identity is unavailable.");

            var relativePath = scopedAccessPath ?? (restoreRead is null
                ? $"api/agent/tasks/{attemptId:D}/storage/access"
                : $"api/agent/restore-tasks/{attemptId:D}/storage/access");

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUri, relativePath));
            request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
            if (scopedAccessPath is null && restoreRead is null)
                request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, connectionId.ToString("D"));
            else
                restoreRead?.AddTo(request);

            try
            {
                using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new StorageException(RefusalKind(response.StatusCode), "Failed to resolve direct storage access.");
                var access = await response.Content.ReadFromJsonAsync<TaskStorageAccessResponse>(options: JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false)
                    ?? throw new StorageException(StorageFailureKind.Io, "Invalid direct storage access response.");
                if (access.AccessToken is not null)
                {
                    _cachedAccessToken = access.AccessToken;
                    _accessTokenExpiresAt = access.ExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(45);
                }
                return access;
            }
            catch (Exception exception) when (exception is not StorageException && exception is HttpRequestException or IOException)
            {
                throw new StorageException(StorageFailureKind.NetworkUnavailable, "The storage service is unavailable.", exception);
            }
        }
    }

    private sealed class PresignedS3ReadProvider(HttpClient http, ExpiringAccessCredential grant) : IStorageProvider
    {
        public StorageProviderId Id { get; } = new(AgentStorageProviders.S3);
        public StorageTopology Topology => StorageTopology.AgentDirect;
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read]);

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A read grant cannot write.");

        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
            IProgress<long>? progress, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A read grant cannot write.");

        public async Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            (await HeadAsync(cancellationToken).ConfigureAwait(false)).Exists;

        public async Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var head = await HeadAsync(cancellationToken).ConfigureAwait(false);
            return head.Exists
                ? new StorageObjectMetadata(new StorageLocation(Id, key), head.SizeBytes, null, head.Modified)
                : null;
        }

        public async Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected,
            CancellationToken cancellationToken)
        {
            var location = new StorageLocation(Id, key);
            var head = await HeadAsync(cancellationToken).ConfigureAwait(false);
            if (!head.Exists) return new(location, StorageVerificationStatus.Missing, StorageVerificationMethod.SizeOnly, null, null);
            return head.SizeBytes == expected.SizeBytes
                ? new(location, StorageVerificationStatus.Verified, StorageVerificationMethod.SizeOnly, head.SizeBytes, null)
                : new(location, StorageVerificationStatus.SizeMismatch, StorageVerificationMethod.SizeOnly, head.SizeBytes, null);
        }

        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A read grant cannot delete.");

        public async Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            var access = await grant.GetAsync(cancellationToken).ConfigureAwait(false);
            var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, Signed(access.GetUrl)), cancellationToken).ConfigureAwait(false);
            try
            {
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                return new ResponseStream(stream, response);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore,
            CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A read grant cannot enumerate.");

        private async Task<(bool Exists, long SizeBytes, string? ETag, DateTimeOffset Modified)> HeadAsync(CancellationToken cancellationToken)
        {
            try
            {
                var access = await grant.GetAsync(cancellationToken).ConfigureAwait(false);
                using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Head, Signed(access.HeadUrl)), cancellationToken).ConfigureAwait(false);
                return (true, response.Content.Headers.ContentLength ?? 0, response.Headers.ETag?.ToString(),
                    response.Content.Headers.LastModified ?? DateTimeOffset.MinValue);
            }
            catch (StorageException error) when (error.Kind == StorageFailureKind.NotFound)
            {
                return (false, 0, null, default);
            }
        }

        private static Uri Signed(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var signed)
            ? signed
            : throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage read grant is invalid.");

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The storage target is unreachable.", exception); }
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            response.Dispose();
            throw new StorageException(status switch
            {
                HttpStatusCode.NotFound => StorageFailureKind.NotFound,
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => StorageFailureKind.AccessDenied,
                HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => StorageFailureKind.NetworkUnavailable,
                _ => StorageFailureKind.Io
            }, "The storage target refused the read.");
        }
    }

    private sealed class PresignedS3DeleteProvider(HttpClient http, Uri deleteUrl) : IStorageProvider
    {
        private bool _absent;

        public StorageProviderId Id { get; } = new(AgentStorageProviders.S3);
        public StorageTopology Topology => StorageTopology.AgentDirect;
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Delete, StorageCapabilityIds.VerifyAbsence]);

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A delete grant cannot write.");

        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options,
            IProgress<long>? progress, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A delete grant cannot write.");

        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A delete grant cannot read metadata.");

        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected,
            CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A delete grant cannot verify content.");

        public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A delete grant cannot read.");

        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore,
            CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "A delete grant cannot list.");

        public async Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, deleteUrl);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            { throw new StorageException(StorageFailureKind.NetworkUnavailable, "The storage target is unreachable.", exception); }
            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    _absent = true;
                    return true;
                }
                var status = response.StatusCode;
                throw new StorageException(status switch
                {
                    HttpStatusCode.NotFound => StorageFailureKind.NotFound,
                    HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => StorageFailureKind.AccessDenied,
                    HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError => StorageFailureKind.NetworkUnavailable,
                    _ => StorageFailureKind.Io
                }, "The storage target refused the delete.");
            }
        }

        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) => _absent
            ? Task.FromResult(false)
            : Task.FromException<bool>(new StorageException(StorageFailureKind.NotSupported, "A delete grant has no head; absence follows a successful delete."));
    }

    private sealed class AgentGoogleDriveStagingStore(string stagingDirectory) : IGoogleDriveStagingStore
    {
        public async Task<GoogleDriveStagedFile> StageAsync(Stream content, long expectedLength, ContentChecksum checksum, CancellationToken token)
        {
            Directory.CreateDirectory(stagingDirectory);
            var path = Path.Combine(stagingDirectory, $"gdrive_{Guid.NewGuid():N}.staging");
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    var buffer = ArrayPool<byte>.Shared.Rent(65536);
                    try
                    {
                        long length = 0;
                        int count;
                        while ((count = await content.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                        {
                            if (count > expectedLength - length)
                                throw new StorageException(StorageFailureKind.IntegrityMismatch, "Staged length exceeded expectation.");
                            hash.AppendData(buffer, 0, count);
                            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                            length += count;
                        }
                        if (length != expectedLength || !ContentChecksum.Sha256(hash.GetHashAndReset()).Equals(checksum))
                            throw new StorageException(StorageFailureKind.IntegrityMismatch, "Staged file checksum mismatch.");
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                return new GoogleDriveStagedFile(path, token, () =>
                {
                    try { File.Delete(path); } catch { }
                    return ValueTask.CompletedTask;
                });
            }
            catch
            {
                try { File.Delete(path); } catch { }
                throw;
            }
        }
    }

    private sealed class BackendGoogleDriveFileCatalog(
        HttpClient http, AgentBackendEndpoint endpoint, IAgentCredentialStore identities,
        Guid attemptId, Guid lease, Guid connectionId, RestoreRead? restoreRead) : IGoogleDriveFileCatalog
    {
        public async Task<GoogleDriveFileRecord?> FindAsync(Guid tenantId, Guid targetConnectionId, string storageKey, CancellationToken cancellationToken)
        {
            var relative = restoreRead is null
                ? $"api/agent/tasks/{attemptId:D}/storage/catalog?key={Uri.EscapeDataString(storageKey)}"
                : $"api/agent/restore-tasks/{attemptId:D}/storage/catalog?key={Uri.EscapeDataString(storageKey)}";
            using var request = CreateRequest(HttpMethod.Get, relative);
            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode)
                throw new StorageException(StorageFailureKind.AccessDenied, "Failed to query Google Drive catalog.");
            var record = await response.Content.ReadFromJsonAsync<TaskStorageCatalogRecord>(options: JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
            return record is null ? null : new GoogleDriveFileRecord(record.FileId, record.ParentFolderId, record.FileName, record.SizeBytes, record.Checksum, record.Md5Checksum);
        }

        public async Task SaveAsync(Guid tenantId, Guid targetConnectionId, string storageKey, GoogleDriveFileRecord record, CancellationToken cancellationToken)
        {
            var relative = $"api/agent/tasks/{attemptId:D}/storage/catalog";
            using var request = CreateRequest(HttpMethod.Post, relative);
            request.Content = JsonContent.Create(new TaskStorageCatalogSaveRequest(
                storageKey,
                new TaskStorageCatalogRecord(record.FileId, record.ParentFolderId, record.FileName, record.SizeBytes, record.Checksum, record.Md5Checksum)));
            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new StorageException(StorageFailureKind.AccessDenied, "Failed to save Google Drive catalog record.");
        }

        public async Task DeleteAsync(Guid tenantId, Guid targetConnectionId, string storageKey, string expectedFileId, CancellationToken cancellationToken)
        {
            var relative = $"api/agent/tasks/{attemptId:D}/storage/catalog?key={Uri.EscapeDataString(storageKey)}&expectedFileId={Uri.EscapeDataString(expectedFileId)}";
            using var request = CreateRequest(HttpMethod.Delete, relative);
            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new StorageException(StorageFailureKind.AccessDenied, "Failed to delete Google Drive catalog record.");
        }

        public Task<IReadOnlyList<GoogleDriveCatalogEntry>> ListAsync(Guid tenantId, Guid targetConnectionId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<GoogleDriveCatalogEntry>>([]);

        public Task ReportFindingAsync(Guid tenantId, Guid targetConnectionId, GoogleDriveReconciliationFinding finding, CancellationToken cancellationToken)
            => Task.CompletedTask;

        private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
        {
            var request = new HttpRequestMessage(method, new Uri(endpoint.BaseUri, relativePath));
            request.Headers.TryAddWithoutValidation(AgentProtocolHeader.Name, AgentProtocol.Current.ToString());
            request.Headers.TryAddWithoutValidation(TaskStorageProtocol.LeaseHeader, lease.ToString("D"));
            if (restoreRead is null)
                request.Headers.TryAddWithoutValidation(TaskStorageProtocol.DestinationHeader, connectionId.ToString("D"));
            else
                restoreRead.AddTo(request);
            return request;
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var identity = await identities.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (identity is not null)
                request.Headers.TryAddWithoutValidation("Authorization", identity.Current.ToAuthorizationHeaderValue());
            return await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}

internal sealed class ExpiringAccessCredential(Func<CancellationToken, Task<TaskStorageAccessResponse>> fetch, TimeProvider time,
    TaskStorageAccessResponse initial)
{
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private TaskStorageAccessResponse _current = initial;
    private DateTimeOffset _expiresAt = initial.ExpiresAt ?? DateTimeOffset.MaxValue;

    public async ValueTask<TaskStorageAccessResponse> GetAsync(CancellationToken token)
    {
        if (!IsExpired()) return _current;
        await _lock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (IsExpired())
            {
                _current = await fetch(token).ConfigureAwait(false);
                _expiresAt = _current.ExpiresAt ?? DateTimeOffset.MaxValue;
            }
            return _current;
        }
        finally { _lock.Release(); }
    }

    private bool IsExpired() => time.GetUtcNow() >= _expiresAt - Margin;
}
