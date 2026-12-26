using System.Xml.Linq;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Storage;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.S3;
using BackupPlatform.Api.Backups;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public static class S3MultipartGrantEndpoints
{
    private const int MaximumPartBatch = 100;

    public static IEndpointRouteBuilder MapS3MultipartGrantEndpoints(this IEndpointRouteBuilder backup)
    {
        backup.MapPost("/multipart/parts", GrantPartsAsync);
        backup.MapPost("/multipart/complete", CompleteMultipartAsync);
        backup.MapPost("/multipart/abort", AbortMultipartAsync);
        backup.MapPost("/object/head", HeadObjectAsync);
        backup.MapPost("/object/read", ReadObjectAsync);
        return backup;
    }

    internal sealed record S3GrantContext(
        AccessGrantOperation Operation,
        string GrantProvider,
        Guid OwnerId,
        Guid RowAttemptId,
        AgentIdentity Identity,
        StorageConnection Connection,
        string ObjectKey,
        string? RequestedKey,
        Guid? RunId,
        Guid? OperationId,
        Guid? LeaseToken,
        DateTimeOffset? LeaseExpiresAt,
        DateTimeOffset Now)
    {
        public DateTimeOffset ExpiresAt => ScopedAccessGrant.EffectiveExpiry(Now, LeaseExpiresAt);

        public ScopedAccessGrant Grant => new(Identity.TenantId, Identity.AgentId, Operation, ObjectKey, Connection,
            RunId, OperationId, LeaseToken, ExpiresAt);
    }

    internal static S3GrantContext BackupContext(AgentStorageTransferEndpoints.DirectAccessFence fence, AgentIdentity identity, Guid attemptId,
        string? requestedKey, DateTimeOffset now) =>
        new(AccessGrantOperation.Backup, S3UploadGrantStore.BackupGrantProvider, attemptId, attemptId, identity, fence.Connection!,
            fence.ObjectKey ?? string.Empty, requestedKey, fence.RunId, fence.OperationId ?? attemptId,
            fence.LeaseToken, fence.LeaseExpiresAt, now);

    internal static S3GrantContext ReplicaRepairTargetContext(AgentStorageTransferEndpoints.DirectAccessFence fence, AgentIdentity identity, Guid operationId, Guid rowAttemptId,
        string? requestedKey, DateTimeOffset now) =>
        new(AccessGrantOperation.ReplicaRepairTarget, S3UploadGrantStore.ReplicaRepairTargetGrantProvider, operationId, rowAttemptId, identity,
            fence.Connection!, fence.ObjectKey ?? string.Empty, requestedKey, null, operationId,
            fence.LeaseToken, fence.LeaseExpiresAt, now);

    private static async Task<IResult> GrantPartsAsync(Guid attemptId, TaskStoragePartGrantRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await GrantPartsCoreAsync(BackupContext(fence, agent.Identity!, attemptId, RequestedKey(request), DateTimeOffset.UtcNow),
            body, secrets, auditor, grants, s3, cancellationToken);
    }

    private static async Task<IResult> CompleteMultipartAsync(Guid attemptId, TaskStorageMultipartCompleteRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await CompleteCoreAsync(BackupContext(fence, agent.Identity!, attemptId, RequestedKey(request), DateTimeOffset.UtcNow),
            body, secrets, grants, s3, cancellationToken);
    }

    private static async Task<IResult> AbortMultipartAsync(Guid attemptId, TaskStorageMultipartAbortRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await AbortCoreAsync(BackupContext(fence, agent.Identity!, attemptId, RequestedKey(request), DateTimeOffset.UtcNow),
            body, secrets, grants, s3, cancellationToken);
    }

    private static async Task<IResult> HeadObjectAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent,
        IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await HeadCoreAsync(BackupContext(fence, agent.Identity!, attemptId, RequestedKey(request), DateTimeOffset.UtcNow),
            secrets, grants, s3, cancellationToken);
    }
    private static async Task<IResult> ReadObjectAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent,
        IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await ReadCoreAsync(BackupContext(fence, agent.Identity!, attemptId, RequestedKey(request), DateTimeOffset.UtcNow),
            secrets, auditor, grants, s3, cancellationToken);
    }

    internal static async Task<IResult> EnsureUploadCoreAsync(S3GrantContext context, long sizeBytes, string checksum,
        ISecretProvider secrets, IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3,
        CancellationToken cancellationToken)
    {
        if (KeyRefusal(context) is { } refused) return refused;
        var credential = await CredentialAsync(context.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = context.ExpiresAt;
        var existing = await grants.GetAsync(context.Identity.TenantId, context.RowAttemptId, context.Connection.Id, cancellationToken, context.GrantProvider);
        if (existing is not null && existing.OwnerId != context.OwnerId)
        {
            if (existing.Status == S3UploadGrantStatus.Open)
                await s3.AbortAsync(context.Connection, credential, new StorageObjectKey(existing.Key), existing.UploadId, expiresAt, cancellationToken);
            existing = null;
        }
        if (existing is { Status: S3UploadGrantStatus.Completed } completed)
        {
            if (completed.Key != context.ObjectKey || completed.ExpectedLength != sizeBytes || completed.ExpectedChecksum != checksum)
                return Results.Conflict(new AgentApiError { Error = "already_completed", Message = "A different multipart upload is already completed for this destination." });
            var head = await s3.HeadAsync(context.Connection, credential, new StorageObjectKey(completed.Key), expiresAt, cancellationToken);
            if (!head.Exists || head.Size != completed.ExpectedLength)
                return Results.Conflict(new AgentApiError { Error = "integrity_mismatch", Message = "The completed object does not match the upload intent." });
            await auditor.IssuedAsync(context.Grant, cancellationToken);
            return Results.Ok(StartResponse(completed, expiresAt) with
            {
                Completed = true,
                SizeBytes = head.Size,
                ETag = head.ETag,
                LastModifiedUtc = head.Modified
            });
        }
        if (existing is { Status: S3UploadGrantStatus.Open } open && open.Key == context.ObjectKey && open.ExpectedLength == sizeBytes
            && open.ExpectedChecksum == checksum)
        {
            await auditor.IssuedAsync(context.Grant, cancellationToken);
            return Results.Ok(StartResponse(open, expiresAt));
        }
        if (existing is { Status: S3UploadGrantStatus.Open } stale)
            await s3.AbortAsync(context.Connection, credential, new StorageObjectKey(stale.Key), stale.UploadId, expiresAt, cancellationToken);

        var partSize = PartSizeBytes(sizeBytes);
        var uploadId = await s3.CreateAsync(context.Connection, credential, new StorageObjectKey(context.ObjectKey), expiresAt, cancellationToken);
        var state = new S3UploadGrantState(context.OwnerId, context.Connection.Id, context.Identity.AgentId.Value,
            context.RunId, null, context.ObjectKey, uploadId, sizeBytes, checksum, partSize, DateTimeOffset.UtcNow);
        await grants.SaveAsync(context.Identity.TenantId, context.RowAttemptId, state, cancellationToken, context.GrantProvider);
        await auditor.IssuedAsync(context.Grant, cancellationToken);
        return Results.Ok(StartResponse(state, expiresAt));
    }

    internal static async Task<IResult> GrantPartsCoreAsync(S3GrantContext context, TaskStoragePartGrantRequest body,
        ISecretProvider secrets, IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3,
        CancellationToken cancellationToken)
    {
        if (KeyRefusal(context) is { } refused) return refused;
        var state = await grants.GetAsync(context.Identity.TenantId, context.RowAttemptId, context.Connection.Id, cancellationToken, context.GrantProvider);
        if (state is null || state.OwnerId != context.OwnerId || state.UploadId != body.UploadId || state.Key != context.ObjectKey || state.Status != S3UploadGrantStatus.Open)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is not bound to this operation." });
        if (body.PartNumbers is not { Count: > 0 and <= MaximumPartBatch } numbers
            || numbers.Distinct().Count() != numbers.Count || numbers.Any(number => number < 1 || number > state.PartCount))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The requested part numbers are outside the granted range." });
        if (body.PartDigests is not { Count: > 0 } supplied || supplied.Count != numbers.Count
            || supplied.Select(digest => digest?.PartNumber).Distinct().Count() != numbers.Count
            || supplied.Any(digest => digest is null || !numbers.Contains(digest.PartNumber) || !IsMd5Digest(digest.ContentMd5Base64)))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Every granted part needs a valid MD5 digest." });
        var digests = supplied.ToDictionary(digest => digest.PartNumber, digest => digest.ContentMd5Base64);
        var credential = await CredentialAsync(context.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = context.ExpiresAt;
        var parts = numbers.Select(number => new TaskStoragePartGrant(number,
            s3.Presign(context.Connection, credential, HttpMethod.Put, new StorageObjectKey(state.Key),
                new Dictionary<string, string> { ["partNumber"] = number.ToString(), ["uploadId"] = state.UploadId }, expiresAt,
                new Dictionary<string, string> { ["content-md5"] = digests[number] }).ToString(),
            expiresAt)).ToArray();
        await auditor.IssuedAsync(context.Grant, cancellationToken);
        return Results.Ok(new TaskStoragePartGrantResponse(parts));
    }

    internal static async Task<IResult> CompleteCoreAsync(S3GrantContext context, TaskStorageMultipartCompleteRequest body,
        ISecretProvider secrets, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        if (KeyRefusal(context) is { } refused) return refused;
        var state = await grants.GetAsync(context.Identity.TenantId, context.RowAttemptId, context.Connection.Id, cancellationToken, context.GrantProvider);
        if (state is null || state.OwnerId != context.OwnerId || state.UploadId != body.UploadId || state.Key != context.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is not bound to this operation." });
        if (state.Status == S3UploadGrantStatus.Completed)
        {
            var completedCredential = await CredentialAsync(context.Connection, secrets, cancellationToken);
            if (completedCredential is null)
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
            var completedExpiry = context.ExpiresAt;
            var completedHead = await s3.HeadAsync(context.Connection, completedCredential, new StorageObjectKey(state.Key), completedExpiry, cancellationToken);
            if (!completedHead.Exists || completedHead.Size != state.ExpectedLength)
                return Results.Conflict(new AgentApiError { Error = "integrity_mismatch", Message = "The completed object does not match the upload intent." });
            return Results.Ok(new TaskStorageMultipartCompleteResponse(state.Key, completedHead.Size,
                completedHead.ETag ?? state.CompletedETag ?? string.Empty, completedHead.Modified));
        }
        if (state.Status != S3UploadGrantStatus.Open)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is no longer open." });
        if (body.Parts is not { Count: > 0 } acknowledged || acknowledged.Select(part => part.PartNumber).Distinct().Count() != acknowledged.Count
            || acknowledged.Any(part => part.PartNumber < 1 || part.PartNumber > state.PartCount || string.IsNullOrWhiteSpace(part.ETag)))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The acknowledged parts are outside the granted range." });

        var credential = await CredentialAsync(context.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = context.ExpiresAt;
        var key = new StorageObjectKey(state.Key);
        IReadOnlyList<(int Number, string ETag)> remote;
        try { remote = await s3.ListPartsAsync(context.Connection, credential, key, state.UploadId, expiresAt, cancellationToken); }
        catch (StorageException error) when (error.Kind == StorageFailureKind.NotFound)
        {
            var reconciled = await s3.HeadAsync(context.Connection, credential, key, expiresAt, cancellationToken);
            if (!reconciled.Exists)
                return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload no longer exists." });
            if (reconciled.Size != state.ExpectedLength)
                return Results.Conflict(new AgentApiError { Error = "integrity_mismatch", Message = "The completed object does not match the upload intent." });
            await grants.SaveAsync(context.Identity.TenantId, context.RowAttemptId, state with
            {
                Status = S3UploadGrantStatus.Completed,
                CompletedETag = reconciled.ETag,
                CompletedAt = DateTimeOffset.UtcNow
            }, cancellationToken, context.GrantProvider);
            return Results.Ok(new TaskStorageMultipartCompleteResponse(state.Key, reconciled.Size,
                reconciled.ETag ?? string.Empty, reconciled.Modified));
        }

        var providerParts = remote.ToDictionary(part => part.Number, part => Normalize(part.ETag));
        if (providerParts.Count != acknowledged.Count || acknowledged.Any(part =>
                !providerParts.TryGetValue(part.PartNumber, out var etag) || etag != Normalize(part.ETag)))
            return Results.Conflict(new AgentApiError { Error = "part_mismatch", Message = "The provider does not acknowledge the parts the agent reported." });
        if (providerParts.Keys.Order().SequenceEqual(Enumerable.Range(1, state.PartCount)) is false)
            return Results.Conflict(new AgentApiError { Error = "part_mismatch", Message = "The provider is missing granted parts." });

        var completed = new XElement("CompleteMultipartUpload", acknowledged.OrderBy(part => part.PartNumber).Select(part =>
            new XElement("Part", new XElement("PartNumber", part.PartNumber), new XElement("ETag", part.ETag))));
        try
        {
            await s3.CompleteAsync(context.Connection, credential, key, state.UploadId, completed, expiresAt, cancellationToken);
        }
        catch (StorageException error) when (error.Kind == StorageFailureKind.AlreadyExists)
        {
            return Results.Conflict(new AgentApiError { Error = "already_exists", Message = "An object already exists at this key." });
        }

        var head = await s3.HeadAsync(context.Connection, credential, key, expiresAt, cancellationToken);
        if (!head.Exists || head.Size != state.ExpectedLength)
            return Results.Conflict(new AgentApiError { Error = "integrity_mismatch", Message = "The completed object does not match the upload intent." });
        var etag = head.ETag ?? string.Empty;
        await grants.SaveAsync(context.Identity.TenantId, context.RowAttemptId, state with
        {
            Status = S3UploadGrantStatus.Completed,
            CompletedETag = etag,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken, context.GrantProvider);
        return Results.Ok(new TaskStorageMultipartCompleteResponse(state.Key, head.Size, etag, head.Modified));
    }

    internal static async Task<IResult> AbortCoreAsync(S3GrantContext context, TaskStorageMultipartAbortRequest body,
        ISecretProvider secrets, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        if (KeyRefusal(context) is { } refused) return refused;
        var state = await grants.GetAsync(context.Identity.TenantId, context.RowAttemptId, context.Connection.Id, cancellationToken, context.GrantProvider);
        if (state is null || state.OwnerId != context.OwnerId || state.UploadId != body.UploadId || state.Key != context.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is not bound to this operation." });
        if (state.Status == S3UploadGrantStatus.Completed)
            return Results.Conflict(new AgentApiError { Error = "already_completed", Message = "A completed upload cannot be aborted." });
        if (state.Status == S3UploadGrantStatus.Aborted) return Results.Ok();

        var credential = await CredentialAsync(context.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = context.ExpiresAt;
        await s3.AbortAsync(context.Connection, credential, new StorageObjectKey(state.Key), state.UploadId, expiresAt, cancellationToken);
        await grants.SaveAsync(context.Identity.TenantId, context.RowAttemptId, state with { Status = S3UploadGrantStatus.Aborted }, cancellationToken, context.GrantProvider);
        return Results.Ok();
    }

    internal static async Task<IResult> HeadCoreAsync(S3GrantContext context,
        ISecretProvider secrets, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        if (KeyRefusal(context) is { } refused) return refused;
        var state = await grants.GetAsync(context.Identity.TenantId, context.RowAttemptId, context.Connection.Id, cancellationToken, context.GrantProvider);
        if (state is null || state.OwnerId != context.OwnerId || state.Key != context.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The object is not bound to this operation." });
        var credential = await CredentialAsync(context.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = context.ExpiresAt;
        var head = await s3.HeadAsync(context.Connection, credential, new StorageObjectKey(state.Key), expiresAt, cancellationToken);
        return Results.Ok(new TaskStorageObjectHeadResponse(head.Exists, head.Size, head.ETag, head.Modified));
    }
    private const int ReadGrantSeconds = 60;
    private const int Md5DigestBytes = 16;

    internal static async Task<IResult> ReadCoreAsync(S3GrantContext context,
        ISecretProvider secrets, IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        if (KeyRefusal(context) is { } refused) return refused;
        var state = await grants.GetAsync(context.Identity.TenantId, context.RowAttemptId, context.Connection.Id, cancellationToken, context.GrantProvider);
        if (state is null || state.OwnerId != context.OwnerId || state.Key != context.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The object is not bound to this operation." });
        if (state.Status != S3UploadGrantStatus.Completed)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The object is not completed." });
        var credential = await CredentialAsync(context.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var now = DateTimeOffset.UtcNow;
        var expiresAt = context.ExpiresAt < now.AddSeconds(ReadGrantSeconds) ? context.ExpiresAt : now.AddSeconds(ReadGrantSeconds);
        var readContext = context with { Operation = AccessGrantOperation.BackupRead, Now = now, LeaseExpiresAt = expiresAt };
        await auditor.IssuedAsync(readContext.Grant, cancellationToken);
        return Results.Ok(new TaskStorageObjectReadGrantResponse(
            s3.Presign(context.Connection, credential, HttpMethod.Get, new StorageObjectKey(state.Key), null, expiresAt).ToString(), expiresAt));
    }

    private static bool IsMd5Digest(string? value)
    {
        if (value is null) return false;
        try { return Convert.FromBase64String(value).Length == Md5DigestBytes; }
        catch (FormatException) { return false; }
    }

    private static IResult? KeyRefusal(S3GrantContext context)
    {
        if (string.IsNullOrEmpty(context.ObjectKey))
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The operation has no pinned object key." });
        if (context.RequestedKey is { Length: > 0 } requested && requested != context.ObjectKey)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The storage key is outside the pinned assignment." });
        return null;
    }

    private static TaskStorageMultipartStartResponse StartResponse(S3UploadGrantState state, DateTimeOffset expiresAt) =>
        new(state.UploadId, state.Key, state.PartSizeBytes, state.PartCount, expiresAt);

    private static string? RequestedKey(HttpRequest request) => request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault();

    internal static async Task<S3Credential?> CredentialAsync(StorageConnection connection, ISecretProvider secrets, CancellationToken cancellationToken)
    {
        try
        {
            var fields = await NetworkStorageConnectionProviderFactory.ReadFieldsAsync(connection, secrets, cancellationToken);
            return new S3Credential(fields["accessKey"], fields["secretKey"], fields.GetValueOrDefault("sessionToken"));
        }
        catch (StorageException) { return null; }
        catch (SecretUndecryptableException) { return null; }
    }

    internal static long PartSizeBytes(long length)
    {
        var partSize = Math.Max(8L * 1024 * 1024, (length + 9999) / 10000);
        if (partSize > 5L * 1024 * 1024 * 1024 || length > 5L * 1024 * 1024 * 1024 * 1024)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The object exceeds S3 multipart limits.");
        return partSize;
    }

    private static string Normalize(string etag) => etag.Trim().Trim('"');
}
