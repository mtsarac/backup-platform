using System.Buffers;
using System.Text.Json;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.Transfer;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Api.Backups;
using BackupPlatform.StorageProviders.GoogleDrive;
using BackupPlatform.StorageProviders.Sftp;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Api.Storage;
namespace BackupPlatform.Api.Endpoints;

public static class AgentStorageTransferEndpoints
{
    public static IEndpointRouteBuilder MapAgentStorageTransferEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var backup = endpoints.MapGroup("/api/agent/tasks/{attemptId:guid}/storage")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent);
        backup.MapPut("/content", RelayRetired).DisableAntiforgery();
        backup.MapGet("/content", RelayRetired);
        backup.MapGet("/metadata", RelayRetired);
        backup.MapPost("/verify", RelayRetired);
        backup.MapDelete("/content", RelayRetired);
        backup.MapPost("/access", GetBackupStorageAccessAsync);
        backup.MapPost("/abort-access", GetAbortAccessAsync);
        backup.MapPost("/intent", RecordDirectIntentAsync);
        backup.MapGet("/catalog", GetBackupStorageCatalogAsync);
        backup.MapPost("/catalog", SaveBackupStorageCatalogAsync);
        backup.MapDelete("/catalog", DeleteBackupStorageCatalogAsync);
        backup.MapS3MultipartGrantEndpoints();

        var restore = endpoints.MapGroup("/api/agent/restore-tasks/{attemptId:guid}/storage")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent);
        restore.MapGet("/content", RelayRetired);
        restore.MapGet("/metadata", RelayRetired);
        restore.MapPost("/verify", RelayRetired);
        restore.MapPost("/access", GetRestoreStorageAccessAsync);
        restore.MapGet("/catalog", GetRestoreStorageCatalogAsync);
        endpoints.MapPost("/api/agent/restore-tasks/{attemptId:guid}/artifact-key", UnwrapArtifactKeyAsync)
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent);
        return endpoints;
    }

    private static async Task<IResult> UnwrapArtifactKeyAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore restoreStore,
        IDownloadPlatformStore downloadStore, ITenantWrapKeyPlatformStore keys, CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return Results.Unauthorized();
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || !Guid.TryParse(request.Headers[TaskStorageProtocol.RestoreHeader], out var operationId))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing lease or operation header." });

        var tenant = agent.Identity.TenantId;
        var operation = await restoreStore.GetAsync(tenant, operationId, cancellationToken);
        if (operation is null || operation.AgentId != agent.Identity.AgentId
            || operation.CurrentAttempt.Id != attemptId || !operation.CurrentAttempt.HasLease(lease, DateTimeOffset.UtcNow))
            return Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "The restore attempt lease is invalid." });

        var artifact = await downloadStore.GetArtifactAsync(tenant, operation.ArtifactId, cancellationToken);
        if (artifact is not { Format: BackupArtifact.BpeFormat, EncryptionKeyId: { } keyId, EncryptionWrappedDekBase64: { } wrapped })
            return Results.Conflict(new AgentApiError { Error = "artifact_not_encrypted", Message = "The artifact has no encryption key." });

        byte[] dek;
        try { dek = await keys.UnwrapDekAsync(tenant, "restore_attempt", attemptId, keyId, Convert.FromBase64String(wrapped), cancellationToken); }
        catch (TenantWrapKeyUnavailableException) { return Results.Conflict(new AgentApiError { Error = "key_unavailable", Message = "The artifact key is unavailable." }); }
        try
        {
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            return Results.Json(new ArtifactKeyUnwrapResponse { DekBase64 = Convert.ToBase64String(dek) });
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(dek); }
    }

    private static IResult RelayRetired() => Results.Conflict(new AgentApiError
    {
        Error = "agent_direct_required",
        Message = "External storage relay is retired. Upgrade the agent and start a new direct-capable operation; existing replicas remain unchanged."
    });


    internal sealed record DirectAccessFence(
        IResult? Result,
        AccessGrantRefusal? Refusal,
        StorageConnection? Connection,
        string? ObjectKey,
        Guid? RunId,
        Guid? JobId,
        Guid? OperationId,
        Guid? LeaseToken,
        DateTimeOffset? LeaseExpiresAt);

    private static AccessGrantRefusal LeaseRefusal(AccessGrantOperation operation, AgentIdentity identity,
        Guid? destination, Guid? runId, Guid? operationId) =>
        new(AccessGrantRefusalReason.LeaseConflict, operation, identity.TenantId, identity.AgentId, destination, runId, operationId);

    private static AccessGrantRefusal ExpiryRefusal(AccessGrantOperation operation, AgentIdentity identity,
        Guid? destination, Guid? runId, Guid? operationId) =>
        new(AccessGrantRefusalReason.Expiry, operation, identity.TenantId, identity.AgentId, destination, runId, operationId);

    private static AccessGrantRefusal DestinationRefusal(AccessGrantOperation operation, AgentIdentity identity,
        Guid? destination, Guid? runId, Guid? operationId) =>
        new(AccessGrantRefusalReason.DestinationMismatch, operation, identity.TenantId, identity.AgentId, destination, runId, operationId);

    internal static ScopedAccessGrant GrantFor(AccessGrantOperation operation, AgentIdentity identity,
        DirectAccessFence fence, DateTimeOffset now) =>
        ScopedAccessGrant.Create(operation, identity, fence.Connection!, fence.ObjectKey ?? string.Empty,
            fence.RunId, fence.OperationId, fence.LeaseToken, fence.LeaseExpiresAt, now);

    internal static async Task<IResult> RefuseAsync(IAccessGrantAuditor auditor, AccessGrantRefusal? refusal,
        IResult result, CancellationToken cancellationToken)
    {
        if (refusal is not null) await auditor.RefusedAsync(refusal, cancellationToken);
        return result;
    }

    private const int SmbScopeIdCount = 4;

    private static string? SmbRunPath(ScopedAccessGrant grant)
    {
        var segments = grant.ObjectKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var start = -1;
        for (var index = 0; index + SmbScopeIdCount <= segments.Length; index++)
            if (Enumerable.Range(index, SmbScopeIdCount).All(position => IsScopeId(segments, position)))
                start = index;
        if (start < 0) return null;
        return string.Join('/', "tenants", grant.TenantId.Value.ToString("N"), "connections", grant.Destination.Id.ToString("N"),
            string.Join('/', segments[..(start + SmbScopeIdCount)]));
    }

    private static bool IsScopeId(IReadOnlyList<string> segments, int index) =>
        Guid.TryParseExact(segments[index], "N", out var id) && id != Guid.Empty;

    internal static async Task<DirectAccessFence> FenceDirectBackupAccessAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore store,
        IStorageConnectionPlatformStore connections, string? requiredProvider, CancellationToken cancellationToken)
    {
        if (agent.Identity is null)
            return new(Results.Unauthorized(), null, null, null, null, null, null, null, null);
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty)
            return new(Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing lease header." }), null, null, null, null, null, null, null, null);
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.DestinationHeader].FirstOrDefault(), out var named) || named == Guid.Empty)
            return new(Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The destination header is missing or invalid." }), null, null, null, null, null, null, null, null);

        var now = DateTimeOffset.UtcNow;
        var claim = await store.GetAttemptAsync(agent.Identity.TenantId, agent.Identity.AgentId, attemptId, cancellationToken);
        if (claim is null || claim.Run.CurrentAttempt.Id != attemptId || claim.Attempt.LeaseToken != lease)
            return new(Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "Invalid lease or storage target." }),
                LeaseRefusal(AccessGrantOperation.Backup, agent.Identity, named, claim?.Run.Id, attemptId), null, null, claim?.Run.Id, claim?.Run.JobId, attemptId, null, null);
        if (!claim.Attempt.HasLease(lease, now))
            return new(Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "Invalid lease or storage target." }),
                claim.Attempt.LeaseExpiresAt is { } expiresAt && expiresAt <= now
                    ? ExpiryRefusal(AccessGrantOperation.Backup, agent.Identity, named, claim.Run.Id, attemptId)
                    : LeaseRefusal(AccessGrantOperation.Backup, agent.Identity, named, claim.Run.Id, attemptId),
                null, null, claim.Run.Id, claim.Run.JobId, attemptId, lease, claim.Attempt.LeaseExpiresAt);

        var destination = claim.Run.Configuration.Destinations.SingleOrDefault(candidate => candidate.StorageConnectionId == named);
        if (destination is not { StorageProvider: StorageProviderTypes.Sftp or StorageProviderTypes.GoogleDrive or StorageProviderTypes.S3 or StorageProviderTypes.Smb, Direct: true, StorageConnectionId: { } connectionId }
            || (requiredProvider is not null && destination.StorageProvider != requiredProvider))
            return new(Results.Conflict(new AgentApiError { Error = "destination_not_authorized", Message = "The destination is not part of this run or not direct mode." }),
                DestinationRefusal(AccessGrantOperation.Backup, agent.Identity, named, claim.Run.Id, attemptId),
                null, null, claim.Run.Id, claim.Run.JobId, attemptId, lease, claim.Attempt.LeaseExpiresAt);

        var connection = (await connections.FindAsync(connectionId, agent.Identity.TenantId, cancellationToken))?.Connection;
        if (connection is null || connection.TenantId != agent.Identity.TenantId || connection.ProviderType != destination.StorageProvider || !connection.EffectiveEnabled)
            return new(Results.Conflict(new AgentApiError { Error = "destination_unavailable", Message = "The destination storage connection is not available." }),
                DestinationRefusal(AccessGrantOperation.Backup, agent.Identity, named, claim.Run.Id, attemptId),
                null, null, claim.Run.Id, claim.Run.JobId, attemptId, lease, claim.Attempt.LeaseExpiresAt);

        string key;
        if (request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault() is { Length: > 0 } suppliedKey)
        {
            if (!ManagedBackupLayout.TryParseStorageKey(suppliedKey, out var layout) || layout is null || layout.IsPartial
                || layout.TenantId != agent.Identity.TenantId.Value || layout.AttemptId != attemptId
                || layout.JobId != claim.Run.JobId || layout.RunId != claim.Run.Id)
                return new(Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "A bounded attempt-owned storage key is required." }),
                    null, null, null, claim.Run.Id, claim.Run.JobId, attemptId, lease, claim.Attempt.LeaseExpiresAt);
            key = suppliedKey;
        }
        else key = ManagedBackupLayout.AttemptScope(agent.Identity.TenantId.Value, claim.Run.JobId, claim.Run.Id, attemptId);
        return new(null, null, connection, key, claim.Run.Id, claim.Run.JobId, attemptId, lease, claim.Attempt.LeaseExpiresAt);
    }

    private static async Task<DirectAccessFence> FenceDirectRestoreAccessAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore store,
        IDownloadPlatformStore downloadStore, IStorageConnectionPlatformStore connections, string? requiredProvider, CancellationToken cancellationToken)
    {
        if (agent.Identity is null)
            return new(Results.Unauthorized(), null, null, null, null, null, null, null, null);
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || !Guid.TryParse(request.Headers[TaskStorageProtocol.RestoreHeader], out var operationId))
            return new(Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing lease or operation header." }), null, null, null, null, null, null, null, null);

        var now = DateTimeOffset.UtcNow;
        var operation = await store.GetAsync(agent.Identity.TenantId, operationId, cancellationToken);
        if (operation is null || operation.AgentId != agent.Identity.AgentId
            || operation.CurrentAttempt.Id != attemptId || operation.CurrentAttempt.LeaseToken != lease)
            return new(Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "The restore attempt lease is invalid." }),
                LeaseRefusal(AccessGrantOperation.Restore, agent.Identity, null, null, operationId), null, null, null, null, operationId, null, null);
        if (!operation.CurrentAttempt.HasLease(lease, now))
            return new(Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "The restore attempt lease is invalid." }),
                operation.CurrentAttempt.LeaseExpiresAt is { } expiresAt && expiresAt <= now
                    ? ExpiryRefusal(AccessGrantOperation.Restore, agent.Identity, null, null, operationId)
                    : LeaseRefusal(AccessGrantOperation.Restore, agent.Identity, null, null, operationId),
                null, null, null, null, operationId, lease, operation.CurrentAttempt.LeaseExpiresAt);

        var artifact = await downloadStore.GetArtifactAsync(agent.Identity.TenantId, operation.ArtifactId, cancellationToken);
        var replica = artifact?.Replicas.SingleOrDefault(r => r.Id == operation.ReplicaId);
        if (replica is null || !StorageProviderTypes.External(replica.StorageProvider) || operation.SourceAccess != RestoreSourceAccess.AgentDirect
            || !Guid.TryParse(replica.StorageTarget, out var connectionId)
            || (requiredProvider is not null && replica.StorageProvider != requiredProvider))
            return new(Results.Conflict(new AgentApiError { Error = "source_inaccessible", Message = "The replica storage is inaccessible or not direct mode." }),
                DestinationRefusal(AccessGrantOperation.Restore, agent.Identity, null, null, operationId), null, null, null, null, operationId, lease, operation.CurrentAttempt.LeaseExpiresAt);

        var connection = (await connections.FindAsync(connectionId, agent.Identity.TenantId, cancellationToken))?.Connection;
        if (connection is null || connection.TenantId != agent.Identity.TenantId || connection.ProviderType != replica.StorageProvider || !connection.EffectiveEnabled)
            return new(Results.Conflict(new AgentApiError { Error = "source_unavailable", Message = "The storage connection is unavailable." }),
                DestinationRefusal(AccessGrantOperation.Restore, agent.Identity, connectionId, null, operationId), null, null, null, null, operationId, lease, operation.CurrentAttempt.LeaseExpiresAt);

        return new(null, null, connection, replica.Key, null, null, operationId, lease, operation.CurrentAttempt.LeaseExpiresAt);
    }

    private static async Task<IResult> RecordDirectIntentAsync(Guid attemptId, TaskStorageVerifyRequest body, HttpRequest request,
        ICurrentAgent agent, IBackupRunPlatformStore store, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections, null, cancellationToken);
        if (fence.Result is not null) return fence.Result;
        var claim = await store.GetAttemptAsync(agent.Identity!.TenantId, agent.Identity.AgentId, attemptId, cancellationToken);
        var key = request.Headers[TaskStorageProtocol.KeyHeader].ToString();
        if (claim is null || body.SizeBytes <= 0 || body.Checksum is not { Length: 64 } || body.Checksum.Any(c => !char.IsAsciiHexDigit(c))
            || !ManagedBackupLayout.TryParseStorageKey(key, out var layout) || layout is null || layout.IsPartial
            || layout.TenantId != fence.Connection!.TenantId.Value || layout.AttemptId != attemptId || layout.JobId != fence.JobId || layout.RunId != fence.RunId)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "A bounded attempt-owned upload intent is required." });
        if (claim.MaxArtifactBytes is { } maximum && body.SizeBytes > maximum)
            return Results.Conflict(new AgentApiError { Error = "quota_exceeded", Message = "The artifact exceeds its reserved storage capacity." });
        var command = new BackupLeaseCommand(agent.Identity.TenantId, agent.Identity.AgentId, attemptId,
            Guid.Parse(request.Headers[TaskStorageProtocol.LeaseHeader]!), DateTimeOffset.UtcNow);
        if (await store.RecordTransferAsync(command, new(fence.Connection.Id, key, body.SizeBytes, body.Checksum), cancellationToken)
            != BackupMutationResult.Accepted)
            return Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "The upload intent could not be recorded." });
        if (fence.Connection.ProviderType != StorageProviderTypes.S3) return Results.Ok();

        return await S3MultipartGrantEndpoints.EnsureUploadCoreAsync(
            S3MultipartGrantEndpoints.BackupContext(fence, agent.Identity, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            body.SizeBytes, body.Checksum, secrets, auditor, grants, s3, cancellationToken);
    }

    private static async Task<IResult> GetAbortAccessAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore store,
        IStorageConnectionPlatformStore connections, TerminalTransferCleanup cleanup, IBackupStorageResolver storages, IAccessGrantAuditor auditor,
        CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return Results.Unauthorized();
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.DestinationHeader].FirstOrDefault(), out var named) || named == Guid.Empty)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The destination header is missing or invalid." });

        var claim = await store.GetAttemptAsync(agent.Identity.TenantId, agent.Identity.AgentId, attemptId, cancellationToken);
        if (claim is null || !claim.Attempt.IsTerminal)
            return await RefuseAsync(auditor, LeaseRefusal(AccessGrantOperation.AbortCleanup, agent.Identity, named, claim?.Run.Id, attemptId),
                Results.Conflict(new AgentApiError { Error = "attempt_not_terminal", Message = "Abort access is only available for a finished attempt." }), cancellationToken);

        var destination = claim.Run.Configuration.Destinations.SingleOrDefault(candidate => candidate.StorageConnectionId == named);
        if (destination is not { StorageProvider: StorageProviderTypes.S3 or StorageProviderTypes.Sftp or StorageProviderTypes.Smb, Direct: true, StorageConnectionId: { } connectionId })
            return await RefuseAsync(auditor, DestinationRefusal(AccessGrantOperation.AbortCleanup, agent.Identity, named, claim.Run.Id, attemptId),
                Results.Conflict(new AgentApiError { Error = "destination_not_authorized", Message = "The destination is not a direct destination of this run with removable uploads." }), cancellationToken);

        var connection = (await connections.FindAsync(connectionId, agent.Identity.TenantId, cancellationToken))?.Connection;
        if (connection is null || connection.TenantId != agent.Identity.TenantId || connection.ProviderType != destination.StorageProvider)
            return await RefuseAsync(auditor, DestinationRefusal(AccessGrantOperation.AbortCleanup, agent.Identity, named, claim.Run.Id, attemptId),
                Results.Conflict(new AgentApiError { Error = "destination_unavailable", Message = "The destination storage connection is not available." }), cancellationToken);

        request.HttpContext.Response.Headers.CacheControl = "no-store";
        var failure = Results.Conflict(new AgentApiError { Error = "cleanup_failed", Message = "The retained upload cleanup could not be completed." });
        if (destination.StorageProvider == StorageProviderTypes.S3)
        {
            var report = await cleanup.CleanupAsync(agent.Identity.TenantId, attemptId, connectionId, cancellationToken);
            return report.Failed == 0 ? Results.Ok() : failure;
        }

        var key = request.Headers[TaskStorageProtocol.KeyHeader].ToString();
        if (!ManagedBackupLayout.TryParseStorageKey(key, out var layout) || layout is null || layout.IsPartial
            || layout.TenantId != agent.Identity.TenantId.Value || layout.AttemptId != attemptId || layout.RunId != claim.Run.Id || layout.JobId != claim.Run.JobId)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "The upload does not belong to the attempt." });
        var provider = storages.Resolve(agent.Identity.TenantId, destination.StorageProvider, connectionId.ToString("D"));
        if (provider is null) return failure;
        try
        {
            await provider.AbortTransferAsync(new StorageObjectKey(key), request.Headers[TaskStorageProtocol.ProviderStateHeader].ToString(), cancellationToken);
        }
        catch (StorageException)
        {
            await auditor.CleanupAsync(agent.Identity.TenantId, attemptId, connectionId, claim.Run.Id, "failed", "storage_unavailable", cancellationToken);
            return failure;
        }
        await auditor.CleanupAsync(agent.Identity.TenantId, attemptId, connectionId, claim.Run.Id, "cleaned", null, cancellationToken);
        return Results.Ok();
    }

    private static async Task<IResult> GetBackupStorageAccessAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore store,
        IStorageConnectionPlatformStore connections, ISecretProvider secrets, IAccessGrantAuditor auditor,
        GoogleDriveConnectionProviderFactory driveFactory, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections, null, cancellationToken);
        if (fence.Result is not null) return await RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await ResolveAccessResponseAsync(request, GrantFor(AccessGrantOperation.Backup, agent.Identity!, fence, DateTimeOffset.UtcNow),
            secrets, driveFactory, auditor, cancellationToken);
    }

    private static async Task<IResult> GetRestoreStorageAccessAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore store,
        IDownloadPlatformStore downloadStore, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, GoogleDriveConnectionProviderFactory driveFactory, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectRestoreAccessAsync(attemptId, request, agent, store, downloadStore, connections, null, cancellationToken);
        if (fence.Result is not null) return await RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await ResolveAccessResponseAsync(request, GrantFor(AccessGrantOperation.Restore, agent.Identity!, fence, DateTimeOffset.UtcNow),
            secrets, driveFactory, auditor, cancellationToken);
    }

    private static IResult? CatalogKeyConflict(string key, Guid attemptId, Guid tenantId, Guid runId, Guid jobId) =>
        ManagedBackupLayout.TryParseStorageKey(key, out var layout) && layout is not null
        && layout.TenantId == tenantId && layout.AttemptId == attemptId && layout.RunId == runId && layout.JobId == jobId
            ? null
            : Results.Conflict(new AgentApiError { Error = "invalid_key", Message = "The key layout does not match the attempt." });

    private static async Task<IResult> GetBackupStorageCatalogAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore store,
        IStorageConnectionPlatformStore connections, IGoogleDriveFileCatalog catalog, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections, "google-drive", cancellationToken);
        if (fence.Result is not null) return fence.Result;
        var key = request.Query["key"].ToString();
        if (string.IsNullOrWhiteSpace(key)) return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing key query parameter." });
        if (CatalogKeyConflict(key, attemptId, fence.Connection!.TenantId.Value, fence.RunId!.Value, fence.JobId!.Value) is { } conflict) return conflict;
        var record = await catalog.FindAsync(fence.Connection!.TenantId.Value, fence.Connection!.Id, key, cancellationToken);
        return record is null
            ? Results.NotFound()
            : Results.Ok(new TaskStorageCatalogRecord(record.FileId, record.ParentFolderId, record.FileName, record.SizeBytes, record.Checksum, record.Md5Checksum));
    }

    private static async Task<IResult> SaveBackupStorageCatalogAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore store,
        IStorageConnectionPlatformStore connections, IGoogleDriveFileCatalog catalog, TaskStorageCatalogSaveRequest body, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections, "google-drive", cancellationToken);
        if (fence.Result is not null) return fence.Result;
        if (string.IsNullOrWhiteSpace(body?.StorageKey) || body.Record is null || string.IsNullOrWhiteSpace(body.Record.FileId))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Invalid catalog save payload." });
        if (CatalogKeyConflict(body.StorageKey, attemptId, fence.Connection!.TenantId.Value, fence.RunId!.Value, fence.JobId!.Value) is { } conflict) return conflict;
        var record = new GoogleDriveFileRecord(body.Record.FileId, body.Record.ParentFolderId, body.Record.FileName, body.Record.SizeBytes, body.Record.Checksum, body.Record.Md5Checksum);
        await catalog.SaveAsync(fence.Connection!.TenantId.Value, fence.Connection!.Id, body.StorageKey, record, cancellationToken);
        return Results.Ok();
    }

    private static async Task<IResult> DeleteBackupStorageCatalogAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IBackupRunPlatformStore store,
        IStorageConnectionPlatformStore connections, IGoogleDriveFileCatalog catalog, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectBackupAccessAsync(attemptId, request, agent, store, connections, "google-drive", cancellationToken);
        if (fence.Result is not null) return fence.Result;
        var key = request.Query["key"].ToString();
        var expectedFileId = request.Query["expectedFileId"].ToString();
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(expectedFileId))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing key or expectedFileId query parameter." });
        if (CatalogKeyConflict(key, attemptId, fence.Connection!.TenantId.Value, fence.RunId!.Value, fence.JobId!.Value) is { } conflict) return conflict;
        await catalog.DeleteAsync(fence.Connection!.TenantId.Value, fence.Connection!.Id, key, expectedFileId, cancellationToken);
        return Results.Ok();
    }

    private static async Task<IResult> GetRestoreStorageCatalogAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore store,
        IDownloadPlatformStore downloadStore, IStorageConnectionPlatformStore connections, IGoogleDriveFileCatalog catalog, CancellationToken cancellationToken)
    {
        var fence = await FenceDirectRestoreAccessAsync(attemptId, request, agent, store, downloadStore, connections, "google-drive", cancellationToken);
        if (fence.Result is not null) return fence.Result;
        var key = request.Query["key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key != fence.ObjectKey)
            return Results.Conflict(new AgentApiError { Error = "invalid_key", Message = "The key does not match the restored replica." });
        var record = await catalog.FindAsync(fence.Connection!.TenantId.Value, fence.Connection!.Id, key, cancellationToken);
        return record is null
            ? Results.NotFound()
            : Results.Ok(new TaskStorageCatalogRecord(record.FileId, record.ParentFolderId, record.FileName, record.SizeBytes, record.Checksum, record.Md5Checksum));
    }


    internal static async Task<IResult> ResolveAccessResponseAsync(
        HttpRequest request, ScopedAccessGrant grant, ISecretProvider secrets,
        GoogleDriveConnectionProviderFactory driveFactory, IAccessGrantAuditor auditor, CancellationToken cancellationToken)
    {
        var connection = grant.Destination;
        if (connection.ProviderType == StorageProviderTypes.Smb &&
            !request.HttpContext.RequestServices.GetRequiredService<FeatureFlags>().IsEnabled(Features.Smb))
        {
            await auditor.RefusedAsync(new AccessGrantRefusal(AccessGrantRefusalReason.FeatureDisabled, grant.Operation,
                grant.TenantId, grant.AgentId, connection.Id, grant.RunId, grant.OperationId), cancellationToken);
            return Results.NotFound(new { error = "feature_disabled" });
        }
        request.HttpContext.Response.Headers.CacheControl = "no-store";

        async Task<IResult> IssuedAsync(TaskStorageAccessResponse response)
        {
            await auditor.IssuedAsync(grant, cancellationToken);
            return Results.Ok(response);
        }
        if (connection.ProviderType == StorageProviderTypes.S3
            && grant.Operation is AccessGrantOperation.Restore or AccessGrantOperation.Download or AccessGrantOperation.ReplicaRepairSource)
        {
            var credential = await S3MultipartGrantEndpoints.CredentialAsync(connection, secrets, cancellationToken);
            if (credential is null)
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
            var key = new StorageObjectKey(grant.ObjectKey);
            var s3 = request.HttpContext.RequestServices.GetRequiredService<S3MultipartGrantClient>();
            return await IssuedAsync(new TaskStorageAccessResponse
            {
                ProviderType = connection.ProviderType,
                ExpiresAt = grant.ExpiresAt,
                GetUrl = s3.Presign(connection, credential, HttpMethod.Get, key, null, grant.ExpiresAt).ToString(),
                HeadUrl = s3.Presign(connection, credential, HttpMethod.Head, key, null, grant.ExpiresAt).ToString()
            });
        }
        if (connection.ProviderType == StorageProviderTypes.S3 && grant.Operation == AccessGrantOperation.ReplicaDeletion)
        {
            var credential = await S3MultipartGrantEndpoints.CredentialAsync(connection, secrets, cancellationToken);
            if (credential is null)
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
            var s3 = request.HttpContext.RequestServices.GetRequiredService<S3MultipartGrantClient>();
            return await IssuedAsync(new TaskStorageAccessResponse
            {
                ProviderType = connection.ProviderType,
                ExpiresAt = grant.ExpiresAt,
                DeleteUrl = s3.Presign(connection, credential, HttpMethod.Delete, new StorageObjectKey(grant.ObjectKey), null, grant.ExpiresAt).ToString()
            });
        }
        if (connection.ProviderType == StorageProviderTypes.S3
            && grant.Operation is AccessGrantOperation.Backup or AccessGrantOperation.ReplicaRepairTarget)
        {
            await auditor.IssuedAsync(grant, cancellationToken);
            return Results.Ok(new { providerType = connection.ProviderType, expiresAt = grant.ExpiresAt });
        }
        if (connection.ProviderType == StorageProviderTypes.Smb)
        {
            var path = SmbRunPath(grant);
            if (path is null)
                return await RefuseAsync(auditor, new AccessGrantRefusal(AccessGrantRefusalReason.DestinationMismatch,
                    grant.Operation, grant.TenantId, grant.AgentId, connection.Id, grant.RunId, grant.OperationId),
                    Results.Conflict(new AgentApiError { Error = "invalid_key", Message = "The storage key has no run-scoped SMB path." }), cancellationToken);
            try
            {
                var fields = await NetworkStorageConnectionProviderFactory.ReadFieldsAsync(connection, secrets, cancellationToken);
                return await IssuedAsync(new TaskStorageAccessResponse
                {
                    ProviderType = connection.ProviderType, Configuration = connection.Configuration,
                    Username = fields.GetValueOrDefault("username"),
                    Password = fields.GetValueOrDefault("password"), Domain = fields.GetValueOrDefault("domain"),
                    ExpiresAt = grant.ExpiresAt, Path = path
                });
            }
            catch (SecretUndecryptableException)
            {
                await StorageSecretReauthorizationMarker.MarkAsync(
                    request.HttpContext.RequestServices.GetRequiredService<DbContextOptions<PlatformDbContext>>(), connection);
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The stored storage credentials cannot be decrypted (the encryption key ring may have been lost or replaced). Re-enter the credentials or reauthorize the connection." });
            }
            catch (StorageException)
            {
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The storage credentials are unavailable." });
            }
        }
        if (connection.ProviderType == StorageProviderTypes.GoogleDrive)
        {
            var tokenResult = await driveFactory.GetAccessTokenWithExpiryAsync(connection, secrets, cancellationToken);
            return await IssuedAsync(new TaskStorageAccessResponse
            {
                ProviderType = StorageProviderTypes.GoogleDrive,
                AccessToken = tokenResult.AccessToken,
                ExpiresAt = tokenResult.ExpiresAt,
                FolderId = connection.Configuration.GetValueOrDefault("folderId")
            });
        }

        if (connection.ProviderType == StorageProviderTypes.Sftp)
        {
            var config = connection.Configuration;
            int.TryParse(config.GetValueOrDefault("port"), out var port);
            if (port <= 0) port = 22;

            var authType = config.GetValueOrDefault("authenticationType");
            if (string.IsNullOrWhiteSpace(authType) || authType is not (SftpConfiguration.AuthTypePassword or SftpConfiguration.AuthTypePrivateKey))
            {
                return Results.Conflict(new AgentApiError { Error = "invalid_configuration", Message = "SFTP connection authenticationType is required." });
            }

            var remoteBaseDir = config.GetValueOrDefault("remoteBaseDirectory");
            if (string.IsNullOrWhiteSpace(remoteBaseDir))
            {
                return Results.Conflict(new AgentApiError { Error = "invalid_configuration", Message = "SFTP connection remoteBaseDirectory is required." });
            }

            var reference = connection.SecretReference;
            if (reference is null || !reference.StartsWith($"sc-{connection.Id:N}-", StringComparison.Ordinal))
            {
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "SFTP connection has no valid credentials configured." });
            }

            SftpCredential credential;
            try
            {
                credential = await SftpConnectionProviderFactory.ReadCredentialAsync(secrets, new SecretReference(reference), authType, cancellationToken);
            }
            catch (SecretUndecryptableException)
            {
                await StorageSecretReauthorizationMarker.MarkAsync(
                    request.HttpContext.RequestServices.GetRequiredService<DbContextOptions<PlatformDbContext>>(), connection);
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "The stored storage credentials cannot be decrypted (the encryption key ring may have been lost or replaced). Re-enter the credentials or reauthorize the connection." });
            }
            catch (StorageException)
            {
                return Results.Conflict(new AgentApiError { Error = "authentication_failed", Message = "Failed to load SFTP credentials." });
            }

            return await IssuedAsync(new TaskStorageAccessResponse
            {
                ProviderType = StorageProviderTypes.Sftp,
                Host = config.GetValueOrDefault("host"),
                Port = port,
                Username = config.GetValueOrDefault("username"),
                AuthenticationType = authType,
                RemoteBaseDirectory = remoteBaseDir,
                HostKeyFingerprint = config.GetValueOrDefault("hostKeyFingerprint"),
                Password = credential.Password,
                PrivateKey = credential.PrivateKey,
                Passphrase = credential.Passphrase
            });
        }

        return Results.BadRequest(new AgentApiError { Error = "unsupported_provider", Message = "Direct access is not supported for this provider." });
    }
}
