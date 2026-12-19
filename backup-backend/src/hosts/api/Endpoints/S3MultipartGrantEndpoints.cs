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
        return backup;
    }

    private static async Task<IResult> GrantPartsAsync(Guid attemptId, TaskStoragePartGrantRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        if (ExactKey(request) is null)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The exact storage key is required." });

        var state = await grants.GetAsync(agent.Identity!.TenantId, attemptId, fence.Connection!.Id, cancellationToken);
        if (state is null || state.UploadId != body.UploadId || state.Key != fence.ObjectKey || state.Status != S3UploadGrantStatus.Open)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is not bound to this operation." });
        if (body.PartNumbers is not { Count: > 0 and <= MaximumPartBatch } numbers
            || numbers.Distinct().Count() != numbers.Count || numbers.Any(number => number < 1 || number > state.PartCount))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The requested part numbers are outside the granted range." });

        var credential = await CredentialAsync(fence.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = ScopedAccessGrant.EffectiveExpiry(DateTimeOffset.UtcNow, fence.LeaseExpiresAt);
        var parts = numbers.Select(number => new TaskStoragePartGrant(number,
            s3.Presign(fence.Connection, credential, HttpMethod.Put, new StorageObjectKey(state.Key),
                new Dictionary<string, string> { ["partNumber"] = number.ToString(), ["uploadId"] = state.UploadId }, expiresAt).ToString(),
            expiresAt)).ToArray();
        await auditor.IssuedAsync(AgentStorageTransferEndpoints.GrantFor(AccessGrantOperation.Backup, agent.Identity, fence, DateTimeOffset.UtcNow),
            cancellationToken);
        return Results.Ok(new TaskStoragePartGrantResponse(parts));
    }

    private static async Task<IResult> CompleteMultipartAsync(Guid attemptId, TaskStorageMultipartCompleteRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);

        var state = await grants.GetAsync(agent.Identity!.TenantId, attemptId, fence.Connection!.Id, cancellationToken);
        if (state is null || state.UploadId != body.UploadId || state.Key != fence.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is not bound to this operation." });
        if (state.Status == S3UploadGrantStatus.Completed)
        {
            var completedCredential = await CredentialAsync(fence.Connection, secrets, cancellationToken);
            if (completedCredential is null)
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
            var completedExpiry = ScopedAccessGrant.EffectiveExpiry(DateTimeOffset.UtcNow, fence.LeaseExpiresAt);
            var completedHead = await s3.HeadAsync(fence.Connection, completedCredential, new StorageObjectKey(state.Key), completedExpiry, cancellationToken);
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

        var credential = await CredentialAsync(fence.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = ScopedAccessGrant.EffectiveExpiry(DateTimeOffset.UtcNow, fence.LeaseExpiresAt);
        var key = new StorageObjectKey(state.Key);
        IReadOnlyList<(int Number, string ETag)> remote;
        try { remote = await s3.ListPartsAsync(fence.Connection, credential, key, state.UploadId, expiresAt, cancellationToken); }
        catch (StorageException error) when (error.Kind == StorageFailureKind.NotFound)
        {
            var reconciled = await s3.HeadAsync(fence.Connection, credential, key, expiresAt, cancellationToken);
            if (!reconciled.Exists)
                return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload no longer exists." });
            if (reconciled.Size != state.ExpectedLength)
                return Results.Conflict(new AgentApiError { Error = "integrity_mismatch", Message = "The completed object does not match the upload intent." });
            await grants.SaveAsync(agent.Identity.TenantId, state with
            {
                Status = S3UploadGrantStatus.Completed,
                CompletedETag = reconciled.ETag,
                CompletedAt = DateTimeOffset.UtcNow
            }, cancellationToken);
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
            await s3.CompleteAsync(fence.Connection, credential, key, state.UploadId, completed, expiresAt, cancellationToken);
        }
        catch (StorageException error) when (error.Kind == StorageFailureKind.AlreadyExists)
        {
            return Results.Conflict(new AgentApiError { Error = "already_exists", Message = "An object already exists at this key." });
        }

        var head = await s3.HeadAsync(fence.Connection, credential, key, expiresAt, cancellationToken);
        if (!head.Exists || head.Size != state.ExpectedLength)
            return Results.Conflict(new AgentApiError { Error = "integrity_mismatch", Message = "The completed object does not match the upload intent." });
        var etag = head.ETag ?? string.Empty;
        await grants.SaveAsync(agent.Identity.TenantId, state with
        {
            Status = S3UploadGrantStatus.Completed,
            CompletedETag = etag,
            CompletedAt = DateTimeOffset.UtcNow
        }, cancellationToken);
        return Results.Ok(new TaskStorageMultipartCompleteResponse(state.Key, head.Size, etag, head.Modified));
    }

    private static async Task<IResult> AbortMultipartAsync(Guid attemptId, TaskStorageMultipartAbortRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);

        var state = await grants.GetAsync(agent.Identity!.TenantId, attemptId, fence.Connection!.Id, cancellationToken);
        if (state is null || state.UploadId != body.UploadId || state.Key != fence.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The multipart upload is not bound to this operation." });
        if (state.Status == S3UploadGrantStatus.Completed)
            return Results.Conflict(new AgentApiError { Error = "already_completed", Message = "A completed upload cannot be aborted." });
        if (state.Status == S3UploadGrantStatus.Aborted) return Results.Ok();

        var credential = await CredentialAsync(fence.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = ScopedAccessGrant.EffectiveExpiry(DateTimeOffset.UtcNow, fence.LeaseExpiresAt);
        await s3.AbortAsync(fence.Connection, credential, new StorageObjectKey(state.Key), state.UploadId, expiresAt, cancellationToken);
        await grants.SaveAsync(agent.Identity.TenantId, state with { Status = S3UploadGrantStatus.Aborted }, cancellationToken);
        return Results.Ok();
    }

    private static async Task<IResult> HeadObjectAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent,
        IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await AgentStorageTransferEndpoints.FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections,
            StorageProviderTypes.S3, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        if (ExactKey(request) is null)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The exact storage key is required." });

        var state = await grants.GetAsync(agent.Identity!.TenantId, attemptId, fence.Connection!.Id, cancellationToken);
        if (state is null || state.Key != fence.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_grant", Message = "The object is not bound to this operation." });
        var credential = await CredentialAsync(fence.Connection, secrets, cancellationToken);
        if (credential is null)
            return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
        var expiresAt = ScopedAccessGrant.EffectiveExpiry(DateTimeOffset.UtcNow, fence.LeaseExpiresAt);
        var head = await s3.HeadAsync(fence.Connection, credential, new StorageObjectKey(state.Key), expiresAt, cancellationToken);
        return Results.Ok(new TaskStorageObjectHeadResponse(head.Exists, head.Size, head.ETag, head.Modified));
    }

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

    internal static string? ExactKey(HttpRequest request)
    {
        var key = request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault();
        return !string.IsNullOrWhiteSpace(key) && ManagedBackupLayout.TryParseStorageKey(key, out var layout) && layout is { IsPartial: false }
            ? key : null;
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
