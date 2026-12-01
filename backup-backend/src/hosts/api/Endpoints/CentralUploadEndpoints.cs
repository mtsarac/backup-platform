using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.AspNetCore.Http.Features;

namespace BackupPlatform.Api.Endpoints;

/// <summary>Test seam: runs after the object is published and before the server-owned evidence is persisted, the crash point recovery exists for.</summary>
public sealed class CentralUploadFaults
{
    public Func<CancellationToken, Task>? AfterPublish { get; set; }
}

/// <summary>
/// The central destination's upload path: the agent streams one artifact to the platform. The tenant comes from the agent identity only, the
/// size and SHA-256 recorded as evidence are computed here while writing, and the declared size is the quota reservation the stream may not exceed.
/// </summary>
public static class CentralUploadEndpoints
{
    private static readonly TimeSpan SessionLease = TimeSpan.FromMinutes(5);
    private const long ProgressBytes = 8 * 1024 * 1024;
    private const long SpaceCheckBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapCentralUploadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPut("/api/agent/tasks/{attemptId:guid}/central-upload", UploadAsync)
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .DisableAntiforgery();
        return endpoints;
    }

    private static IResult Refuse(string error, string message, int status = StatusCodes.Status409Conflict) =>
        Results.Json(new AgentApiError { Error = error, Message = message }, statusCode: status);

    private static async Task<IResult> UploadAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore runs,
        IBackupStorageResolver storages, CentralStorageCapacityClient capacity, CentralUploadSessionStore sessions, CentralUploadFaults faults,
        CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return Results.Unauthorized();
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || request.ContentLength is not > 0 || !StorageObjectKey.TryCreate(request.Headers[TaskStorageProtocol.KeyHeader].ToString(), out var key))
            return Refuse("invalid_request", "A lease, a storage key and a content length are required.", StatusCodes.Status400BadRequest);
        var length = request.ContentLength.Value;
        ContentChecksum? expected = null;
        if (request.Headers[TaskStorageProtocol.ChecksumHeader].ToString() is { Length: > 0 } hex)
        {
            try { expected = new ContentChecksum(ChecksumAlgorithm.Sha256, hex); }
            catch (ArgumentException) { return Refuse("invalid_request", "The checksum is not a SHA-256.", StatusCodes.Status400BadRequest); }
        }

        var tenant = agent.Identity.TenantId;
        var now = DateTimeOffset.UtcNow;
        var claim = await runs.GetAttemptAsync(tenant, agent.Identity.AgentId, attemptId, cancellationToken);
        if (claim is null || claim.Run.CurrentAttempt.Id != attemptId || !claim.Attempt.HasLease(lease, now))
            return Refuse("lease_conflict", "The attempt lease is invalid.");
        var storage = storages.Resolve(tenant, "central", "central");
        if (storage is null) return Refuse(CentralUploadErrors.Unavailable, "Central storage is not available for this tenant.", StatusCodes.Status503ServiceUnavailable);

        var space = capacity.TryReserveUpload(storage, length, out var spaceLease);
        if (space != CentralSpaceDecision.Accepted)
            return space == CentralSpaceDecision.InsufficientSpace
                ? Refuse(CentralUploadErrors.InsufficientSpace, "Central storage does not have enough free space for this upload.")
                : Refuse(CentralUploadErrors.Unavailable, "Central storage is not available for this tenant.", StatusCodes.Status503ServiceUnavailable);
        using var heldSpace = spaceLease;

        var name = key!.FileName;
        var temporary = key.Value[..^name.Length] + "." + name + "." + Guid.NewGuid().ToString("N") + ".partial";
        var sessionId = Guid.NewGuid();
        var command = new BackupLeaseCommand(tenant, agent.Identity.AgentId, attemptId, lease, now);
        var opened = await sessions.TryOpenAsync(command, sessionId, temporary, key.Value, length, SessionLease, cancellationToken);
        if (opened != CentralUploadOpen.Opened)
            return opened switch
            {
                CentralUploadOpen.QuotaExceeded => Refuse(CentralUploadErrors.QuotaExceeded, "The upload exceeds the remaining storage quota."),
                CentralUploadOpen.Busy => Refuse(CentralUploadErrors.UploadInProgress, "An upload is already open for this backup run."),
                _ => Refuse("central_upload_refused", "The central upload is not permitted for this attempt.")
            };

        request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = length;
        StorageObjectMetadata stored;
        try
        {
            var body = new BoundedBody(request.Body, length,
                (bytes, publishing) => sessions.ExtendAsync(command with { Now = DateTimeOffset.UtcNow }, sessionId, bytes, SessionLease, CancellationToken.None, publishing),
                spaceLease is null ? null : spaceLease.CheckProgress);
            stored = await storage.PutAsync(key, body, new StoragePutOptions(StorageOverwritePolicy.Fail, expected, length), null, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The provider removes its partial file on every failure that precedes publication; nothing is kept.
            await sessions.AbortAsync(tenant.Value, sessionId, DateTimeOffset.UtcNow, CancellationToken.None);
            return exception switch
            {
                QuotaStopException => Refuse(CentralUploadErrors.QuotaExceeded, "The upload exceeded the storage quota and was stopped."),
                InsufficientSpaceStopException or StorageException { Kind: StorageFailureKind.InsufficientSpace } =>
                    Refuse(CentralUploadErrors.InsufficientSpace, "Central storage does not have enough free space for this upload."),
                StorageException { Kind: StorageFailureKind.IntegrityMismatch } => Refuse(CentralUploadErrors.IntegrityMismatch, "The uploaded content does not match what was declared.", StatusCodes.Status422UnprocessableEntity),
                OperationCanceledException => Refuse("upload_cancelled", "The upload was cancelled.", StatusCodes.Status400BadRequest),
                _ => Refuse(CentralUploadErrors.Incomplete, "The upload could not be completed.", StatusCodes.Status400BadRequest)
            };
        }

        // Deliberately outside the handler above: a failure from here on leaves the session Publishing and recovery adopts or removes the object.
        if (faults.AfterPublish is { } hook) await hook(cancellationToken);
        var checksum = stored.Checksum!.Hex;
        if (!await sessions.PublishAsync(tenant.Value, sessionId, stored.SizeBytes, checksum, DateTimeOffset.UtcNow, CancellationToken.None))
            return Refuse("upload_state_conflict", "The upload session changed while publishing.");
        return Results.Ok(new CentralUploadResponse(key.Value, stored.SizeBytes, checksum));
    }

    private sealed class QuotaStopException : Exception;

    private sealed class InsufficientSpaceStopException : Exception;

    /// <summary>Counts the bytes as they are read, extends the session lease and re-checks the reservation as data arrives, and flips the session to Publishing at the end of the stream.</summary>
    private sealed class BoundedBody(Stream inner, long length, Func<long, bool, Task<bool>> report, Func<long, bool>? checkSpace) : Stream
    {
        private long _total;
        private long _reported;
        private long _spaceChecked;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (checkSpace is not null && _total - _spaceChecked >= SpaceCheckBytes)
            {
                if (!checkSpace(_total)) throw new InsufficientSpaceStopException();
                _spaceChecked = _total;
            }
            var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, length - _total + 1)], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (checkSpace is not null && !checkSpace(_total)) throw new InsufficientSpaceStopException();
                if (!await report(_total, true).ConfigureAwait(false)) throw new QuotaStopException();
                return 0;
            }
            _total += read;
            if (_total > length) throw new QuotaStopException();
            if (_total - _reported >= ProgressBytes)
            {
                if (!await report(_total, false).ConfigureAwait(false)) throw new QuotaStopException();
                _reported = _total;
            }
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
