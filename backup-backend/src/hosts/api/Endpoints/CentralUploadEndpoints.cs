using BackupPlatform.Application.Observability;
using System.Net.Http.Headers;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Domain.Identity;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public sealed class CentralUploadFaults
{
    public Func<CancellationToken, Task>? AfterPublish { get; set; }
}

public static class CentralUploadEndpoints
{
    private static readonly TimeSpan SessionLease = TimeSpan.FromMinutes(5);
    private const long ProgressBytes = 8 * 1024 * 1024;
    private const long SpaceCheckBytes = 1024 * 1024;

    internal const string ScopeNotConfiguredMessage = "Central storage has no folder scope configured for this tenant. The platform administrator must fix the central storage setting.";

    public static IEndpointRouteBuilder MapCentralUploadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/agent/tasks/{attemptId:guid}/central-upload")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .DisableAntiforgery();
        group.MapGet("", GetStatusAsync);
        group.MapPut("", UploadAsync).WithMetadata(new DisableRequestSizeLimitAttribute());
        return endpoints;
    }

    private static IResult Refuse(PlatformMetrics metrics, string error, string message, int status = StatusCodes.Status409Conflict)
    {
        metrics.RecordCentralUploadRefusal(error);
        return Results.Json(new AgentApiError { Error = error, Message = message }, statusCode: status);
    }

    private static IResult RefuseNoStorage(PlatformMetrics metrics, BackupStorageOptions storageOptions, TenantId tenant) =>
        storageOptions.Central?.ScopeFor(tenant.Value) is null
            ? Refuse(metrics, CentralUploadErrors.ScopeNotConfigured, ScopeNotConfiguredMessage, StatusCodes.Status422UnprocessableEntity)
            : Refuse(metrics, CentralUploadErrors.Unavailable, "Central storage is not available for this tenant.", StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> GetStatusAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore runs,
        IBackupStorageResolver storages, BackupStorageOptions storageOptions, CentralUploadSessionStore sessions, BackupRetentionOptions retention, PlatformMetrics metrics,
        IWorkspaceOperationGate gate, CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return Results.Unauthorized();
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || !StorageObjectKey.TryCreate(request.Headers[TaskStorageProtocol.KeyHeader].ToString(), out var key))
            return Refuse(metrics, "invalid_request", "A lease and a storage key are required.", StatusCodes.Status400BadRequest);
        var tenant = agent.Identity.TenantId;
        var now = DateTimeOffset.UtcNow;
        var claim = await runs.GetAttemptAsync(tenant, agent.Identity.AgentId, attemptId, cancellationToken);
        if (claim is null || claim.Run.CurrentAttempt.Id != attemptId || !claim.Attempt.HasLease(lease, now))
            return Refuse(metrics, "lease_conflict", "The attempt lease is invalid.");
        await using var operation = await gate.TryEnterAsync(tenant, cancellationToken);
        if (operation is null) return Refuse(metrics, WorkspaceFenceRefusal.StorageMoving, WorkspaceFenceRefusal.StorageMovingMessage);
        var storage = storages.Resolve(tenant, "central", "central");
        if (storage is null) return RefuseNoStorage(metrics, storageOptions, tenant);
        var command = new BackupLeaseCommand(tenant, agent.Identity.AgentId, attemptId, lease, now);
        var status = await sessions.GetStatusAsync(command, key!.Value, retention.PartialUploadMinimumAge, cancellationToken);
        if (status.StaleTemporaryKey is { } stale)
        {
            try { await storage.DeleteAsync(new StorageObjectKey(stale), cancellationToken); } catch { }
        }
        return status.Outcome switch
        {
            CentralUploadOpen.AlreadyPublished => Results.Ok(new CentralUploadStatusResponse(
                status.Published!.Key, status.Published.SizeBytes, true, status.Published.SizeBytes, status.Published.Checksum)),
            CentralUploadOpen.Busy => Refuse(metrics, CentralUploadErrors.UploadInProgress, "An upload is already open for this backup run."),
            CentralUploadOpen.Opened when status.TemporaryKey is { } temporary => StorageObjectKey.TryCreate(temporary, out var retained)
                ? Results.Ok(new CentralUploadStatusResponse(key.Value, (await storage.GetMetadataAsync(retained!, cancellationToken))?.SizeBytes ?? 0))
                : RefuseUnusableName(metrics),
            CentralUploadOpen.Opened => Results.Ok(new CentralUploadStatusResponse(key.Value, 0)),
            _ => Refuse(metrics, "central_upload_refused", "The central upload is not permitted for this attempt.")
        };
    }

    private static async Task<IResult> UploadAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore runs,
        IBackupStorageResolver storages, BackupStorageOptions storageOptions, CentralStorageCapacityClient capacity, CentralUploadSessionStore sessions, CentralUploadFaults faults, BackupRetentionOptions retention,
        PlatformMetrics metrics, IWorkspaceOperationGate gate, CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return Results.Unauthorized();
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || request.ContentLength is not > 0 || !StorageObjectKey.TryCreate(request.Headers[TaskStorageProtocol.KeyHeader].ToString(), out var key))
            return Refuse(metrics, "invalid_request", "A lease, a storage key and a content length are required.", StatusCodes.Status400BadRequest);
        var chunkLength = request.ContentLength.Value;
        long offsetBytes = 0;
        var totalLength = chunkLength;
        if (request.Headers.ContentRange.ToString() is { Length: > 0 } rawRange)
        {
            if (!ContentRangeHeaderValue.TryParse(rawRange, out var range)
                || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
                || range is not { HasRange: true, HasLength: true, From: { } from, To: { } to, Length: { } total }
                || from < 0 || to < from || total <= to || to - from + 1 != chunkLength)
                return Refuse(metrics, "invalid_request", "The content range is invalid.", StatusCodes.Status400BadRequest);
            offsetBytes = from;
            totalLength = total;
        }
        ContentChecksum? expected = null;
        if (request.Headers[TaskStorageProtocol.ChecksumHeader].ToString() is { Length: > 0 } hex)
        {
            try { expected = new ContentChecksum(ChecksumAlgorithm.Sha256, hex); }
            catch (ArgumentException) { return Refuse(metrics, "invalid_request", "The checksum is not a SHA-256.", StatusCodes.Status400BadRequest); }
        }

        var tenant = agent.Identity.TenantId;
        var now = DateTimeOffset.UtcNow;
        var claim = await runs.GetAttemptAsync(tenant, agent.Identity.AgentId, attemptId, cancellationToken);
        if (claim is null || claim.Run.CurrentAttempt.Id != attemptId || !claim.Attempt.HasLease(lease, now))
            return Refuse(metrics, "lease_conflict", "The attempt lease is invalid.");
        await using var operation = await gate.TryEnterAsync(tenant, cancellationToken);
        if (operation is null) return Refuse(metrics, WorkspaceFenceRefusal.StorageMoving, WorkspaceFenceRefusal.StorageMovingMessage);
        var storage = storages.Resolve(tenant, "central", "central");
        if (storage is null) return RefuseNoStorage(metrics, storageOptions, tenant);

        var space = capacity.TryReserveUpload(storage, chunkLength, out var spaceLease);
        if (space != CentralSpaceDecision.Accepted)
            return space == CentralSpaceDecision.InsufficientSpace
                ? Refuse(metrics, CentralUploadErrors.InsufficientSpace, "Central storage does not have enough free space for this upload.")
                : Refuse(metrics, CentralUploadErrors.Unavailable, "Central storage is not available for this tenant.", StatusCodes.Status503ServiceUnavailable);
        using var heldSpace = spaceLease;
        var command = new BackupLeaseCommand(tenant, agent.Identity.AgentId, attemptId, lease, now);
        var ticket = await sessions.OpenOrResumeAsync(
            command, key!.Value, totalLength, offsetBytes, SessionLease, retention.PartialUploadMinimumAge, cancellationToken);
        if (ticket.StaleTemporaryKey is { } stale)
        {
            try { await storage.DeleteAsync(new StorageObjectKey(stale), cancellationToken); } catch { }
        }
        if (ticket.Outcome != CentralUploadOpen.Opened)
            return ticket.Outcome switch
            {
                CentralUploadOpen.AlreadyPublished when expected is not null && !string.Equals(expected.Hex, ticket.Published!.Checksum, StringComparison.OrdinalIgnoreCase) =>
                    Refuse(metrics, CentralUploadErrors.IntegrityMismatch, "The uploaded content does not match what was declared.", StatusCodes.Status422UnprocessableEntity),
                CentralUploadOpen.AlreadyPublished => Results.Ok(ticket.Published!),
                CentralUploadOpen.QuotaExceeded => Refuse(metrics, CentralUploadErrors.QuotaExceeded, "The upload exceeds the remaining storage quota."),
                CentralUploadOpen.Busy => Refuse(metrics, CentralUploadErrors.UploadInProgress, "An upload is already open for this backup run."),
                CentralUploadOpen.OffsetMismatch => Refuse(metrics, CentralUploadErrors.OffsetMismatch, "The upload offset does not match the retained partial upload."),
                _ => Refuse(metrics, "central_upload_refused", "The central upload is not permitted for this attempt.")
            };

        var sessionId = ticket.SessionId;
        if (!StorageObjectKey.TryCreate(ticket.TemporaryKey, out var sessionKey))
        {
            await sessions.AbortAsync(tenant.Value, sessionId, DateTimeOffset.UtcNow, CancellationToken.None);
            return RefuseUnusableName(metrics);
        }
        var temporaryKey = sessionKey!;
        var existingPartial = await storage.GetMetadataAsync(temporaryKey, cancellationToken);
        var diskBytes = existingPartial?.SizeBytes ?? 0;
        if (offsetBytes > diskBytes)
        {
            await sessions.SuspendAsync(tenant.Value, sessionId, diskBytes, DateTimeOffset.UtcNow, CancellationToken.None);
            return Refuse(metrics, CentralUploadErrors.OffsetMismatch, "The upload offset exceeds the retained partial upload.");
        }

        request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = chunkLength;
        StorageObjectMetadata stored;
        try
        {
            var body = new BoundedBody(request.Body, offsetBytes, chunkLength,
                (bytes, publishing) => sessions.ExtendAsync(command with { Now = DateTimeOffset.UtcNow }, sessionId, bytes, SessionLease, CancellationToken.None, publishing),
                spaceLease is null ? null : spaceLease.CheckProgress);
            var options = new StoragePutOptions(StorageOverwritePolicy.Fail, expected, totalLength)
            {
                ContentOffset = offsetBytes,
                KeepPartialOnFailure = true,
                Checkpoint = new StorageTransferCheckpoint(offsetBytes, temporaryKey.FileName)
            };
            stored = await storage.PutAsync(key, body, options, null, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (exception is QuotaStopException
                or StorageException { Kind: StorageFailureKind.IntegrityMismatch or StorageFailureKind.AlreadyExists or StorageFailureKind.AccessDenied or StorageFailureKind.FolderIsLink or StorageFailureKind.InvalidConfiguration })
            {
                try { await storage.DeleteAsync(temporaryKey, CancellationToken.None); } catch { }
                await sessions.AbortAsync(tenant.Value, sessionId, DateTimeOffset.UtcNow, CancellationToken.None);
                return exception switch
                {
                    QuotaStopException => Refuse(metrics, CentralUploadErrors.QuotaExceeded, "The upload exceeded the storage quota and was stopped."),
                    StorageException { Kind: StorageFailureKind.IntegrityMismatch } => Refuse(metrics, CentralUploadErrors.IntegrityMismatch, "The uploaded content does not match what was declared.", StatusCodes.Status422UnprocessableEntity),
                    _ => Refuse(metrics, "central_upload_refused", "The central upload could not be accepted.")
                };
            }
            long flushed = 0;
            try { flushed = (await storage.GetMetadataAsync(temporaryKey, CancellationToken.None))?.SizeBytes ?? 0; } catch { }
            await sessions.SuspendAsync(tenant.Value, sessionId, flushed, DateTimeOffset.UtcNow, CancellationToken.None);
            return exception switch
            {
                InsufficientSpaceStopException or StorageException { Kind: StorageFailureKind.InsufficientSpace } =>
                    Refuse(metrics, CentralUploadErrors.InsufficientSpace, "Central storage does not have enough free space for this upload."),
                OperationCanceledException => Refuse(metrics, "upload_cancelled", "The upload was cancelled.", StatusCodes.Status400BadRequest),
                _ => Refuse(metrics, CentralUploadErrors.Incomplete, "The upload could not be completed.", StatusCodes.Status400BadRequest)
            };
        }

        if (faults.AfterPublish is { } hook) await hook(cancellationToken);
        var checksum = stored.Checksum!.Hex;
        if (!await sessions.PublishAsync(tenant.Value, sessionId, stored.SizeBytes, checksum, DateTimeOffset.UtcNow, CancellationToken.None))
            return Refuse(metrics, "upload_state_conflict", "The upload session changed while publishing.");
        return Results.Ok(new CentralUploadResponse(key.Value, stored.SizeBytes, checksum));
    }

    private static IResult RefuseUnusableName(PlatformMetrics metrics) =>
        Refuse(metrics, CentralUploadErrors.UnusableName, "Central storage cannot use the name of this backup.", StatusCodes.Status422UnprocessableEntity);

    private sealed class QuotaStopException : Exception;

    private sealed class InsufficientSpaceStopException : Exception;
    private sealed class IncompleteUploadException : Exception;

    private sealed class BoundedBody(Stream inner, long offset, long chunkLength, Func<long, bool, Task<bool>> report, Func<long, bool>? checkSpace) : Stream
    {
        private long _received;
        private long _reported;
        private long _spaceChecked;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (checkSpace is not null && _received - _spaceChecked >= SpaceCheckBytes)
            {
                if (!checkSpace(_received)) throw new InsufficientSpaceStopException();
                _spaceChecked = _received;
            }
            var limit = chunkLength - _received < buffer.Length ? (int)(chunkLength - _received) + 1 : buffer.Length;
            var read = await inner.ReadAsync(buffer[..limit], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (_received < chunkLength) throw new IncompleteUploadException();
                if (checkSpace is not null && !checkSpace(_received)) throw new InsufficientSpaceStopException();
                if (!await report(offset + _received, true).ConfigureAwait(false)) throw new QuotaStopException();
                return 0;
            }
            _received += read;
            if (_received > chunkLength) throw new QuotaStopException();
            if (_received - _reported >= ProgressBytes)
            {
                if (!await report(offset + _received, false).ConfigureAwait(false)) throw new QuotaStopException();
                _reported = _received;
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
