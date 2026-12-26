using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Flags;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.GoogleDrive;
using BackupPlatform.Api.Storage;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public static class ReplicaRepairTaskEndpoints
{
    public static IEndpointRouteBuilder MapReplicaRepairTaskEndpoints(this IEndpointRouteBuilder endpoints)
    {
        if (!endpoints.IsFeatureEnabled(Features.ReplicaRepair)) return endpoints;
        var repairs = endpoints.MapGroup("/api/agent/replica-repairs/{operationId:guid}")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol(), new RequestSizeLimitAttribute(16 * 1024))
            .RequireAuthorization(AuthorizationPolicies.Agent);
        repairs.MapPost("/lease", RenewAsync);
        repairs.MapPost("/pin", PinAsync);
        repairs.MapPost("/progress", ProgressAsync);
        repairs.MapPost("/cleanup-check", CleanupCheckAsync);
        repairs.MapPost("/complete", CompleteAsync);
        repairs.MapPost("/storage/source/access", (Guid operationId, HttpRequest request, ICurrentAgent agent, ReplicaRepairService service,
            IStorageConnectionPlatformStore connections, ISecretProvider secrets, IAccessGrantAuditor auditor, GoogleDriveConnectionProviderFactory driveFactory, CancellationToken cancellationToken) =>
            AccessAsync(operationId, source: true, request, agent, service, connections, secrets, auditor, driveFactory, cancellationToken));
        repairs.MapPost("/storage/target/access", (Guid operationId, HttpRequest request, ICurrentAgent agent, ReplicaRepairService service,
            IStorageConnectionPlatformStore connections, ISecretProvider secrets, IAccessGrantAuditor auditor, GoogleDriveConnectionProviderFactory driveFactory, CancellationToken cancellationToken) =>
            AccessAsync(operationId, source: false, request, agent, service, connections, secrets, auditor, driveFactory, cancellationToken));
        var targetStorage = endpoints.MapGroup("/api/agent/replica-repairs/{operationId:guid}/storage/target")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent);
        targetStorage.MapPost("/intent", TargetIntentAsync);
        targetStorage.MapPost("/multipart/parts", TargetGrantPartsAsync);
        targetStorage.MapPost("/multipart/complete", TargetCompleteAsync);
        targetStorage.MapPost("/multipart/abort", TargetAbortAsync);
        targetStorage.MapPost("/object/head", TargetHeadAsync);
        targetStorage.MapPost("/object/read", TargetReadAsync);
        return endpoints;
    }

    private static async Task<(AgentStorageTransferEndpoints.DirectAccessFence Fence, Guid AttemptId)> FenceTargetAsync(
        Guid operationId, HttpRequest request, ICurrentAgent agent, ReplicaRepairService service,
        IStorageConnectionPlatformStore connections, CancellationToken cancellationToken)
    {
        if (agent.Identity is null)
            return (new(Results.Unauthorized(), null, null, null, null, null, null, null, null), Guid.Empty);
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader].FirstOrDefault(), out var lease) || lease == Guid.Empty)
            return (new(Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing lease header." }),
                null, null, null, null, null, null, null, null), Guid.Empty);

        var identity = agent.Identity;
        var access = await service.ResolveAccessAsync(identity, operationId, lease, source: false, cancellationToken);
        if (access is null)
            return (new(Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "Invalid lease or storage target." }),
                new AccessGrantRefusal(AccessGrantRefusalReason.LeaseConflict, AccessGrantOperation.ReplicaRepairTarget,
                    identity.TenantId, identity.AgentId, null, null, operationId),
                null, null, null, null, operationId, lease, null), Guid.Empty);

        var target = access.Value;
        if (request.Headers[TaskStorageProtocol.DestinationHeader].FirstOrDefault() is { Length: > 0 } named
            && (!Guid.TryParse(named, out var destination) || destination != target.ConnectionId))
            return (new(Results.Conflict(new AgentApiError { Error = "destination_not_authorized", Message = "The destination is not part of this operation." }),
                new AccessGrantRefusal(AccessGrantRefusalReason.DestinationMismatch, AccessGrantOperation.ReplicaRepairTarget,
                    identity.TenantId, identity.AgentId, target.ConnectionId, null, operationId),
                null, null, null, null, operationId, lease, target.LeaseExpiresAt), Guid.Empty);

        var connection = (await connections.FindAsync(target.ConnectionId, identity.TenantId, cancellationToken))?.Connection;
        if (connection is null || connection.TenantId != identity.TenantId || connection.ProviderType != target.StorageProvider
            || target.StorageProvider != StorageProviderTypes.S3 || !connection.EffectiveEnabled)
            return (new(Results.Conflict(new AgentApiError { Error = "storage_unavailable", Message = "The storage connection is not available." }),
                new AccessGrantRefusal(AccessGrantRefusalReason.DestinationMismatch, AccessGrantOperation.ReplicaRepairTarget,
                    identity.TenantId, identity.AgentId, target.ConnectionId, null, operationId),
                null, null, null, null, operationId, lease, target.LeaseExpiresAt), Guid.Empty);

        return (new(null, null, connection, target.ObjectKey, null, null, operationId, lease, target.LeaseExpiresAt), target.AttemptId);
    }

    private static async Task<IResult> TargetIntentAsync(Guid operationId, TaskStorageVerifyRequest body, HttpRequest request,
        ICurrentAgent agent, ReplicaRepairService service, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var (fence, attemptId) = await FenceTargetAsync(operationId, request, agent, service, connections, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        if (body.SizeBytes <= 0 || body.Checksum is not { Length: 64 } || body.Checksum.Any(character => !char.IsAsciiHexDigit(character)))
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "A bounded checksummed upload intent is required." });
        return await S3MultipartGrantEndpoints.EnsureUploadCoreAsync(
            S3MultipartGrantEndpoints.ReplicaRepairTargetContext(fence, agent.Identity!, operationId, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            body.SizeBytes, body.Checksum, secrets, auditor, grants, s3, cancellationToken);
    }

    private static async Task<IResult> TargetGrantPartsAsync(Guid operationId, TaskStoragePartGrantRequest body, HttpRequest request,
        ICurrentAgent agent, ReplicaRepairService service, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var (fence, attemptId) = await FenceTargetAsync(operationId, request, agent, service, connections, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await S3MultipartGrantEndpoints.GrantPartsCoreAsync(
            S3MultipartGrantEndpoints.ReplicaRepairTargetContext(fence, agent.Identity!, operationId, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            body, secrets, auditor, grants, s3, cancellationToken);
    }

    private static async Task<IResult> TargetCompleteAsync(Guid operationId, TaskStorageMultipartCompleteRequest body, HttpRequest request,
        ICurrentAgent agent, ReplicaRepairService service, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var (fence, attemptId) = await FenceTargetAsync(operationId, request, agent, service, connections, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await S3MultipartGrantEndpoints.CompleteCoreAsync(
            S3MultipartGrantEndpoints.ReplicaRepairTargetContext(fence, agent.Identity!, operationId, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            body, secrets, grants, s3, cancellationToken);
    }

    private static async Task<IResult> TargetAbortAsync(Guid operationId, TaskStorageMultipartAbortRequest body, HttpRequest request,
        ICurrentAgent agent, ReplicaRepairService service, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var (fence, attemptId) = await FenceTargetAsync(operationId, request, agent, service, connections, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await S3MultipartGrantEndpoints.AbortCoreAsync(
            S3MultipartGrantEndpoints.ReplicaRepairTargetContext(fence, agent.Identity!, operationId, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            body, secrets, grants, s3, cancellationToken);
    }

    private static async Task<IResult> TargetHeadAsync(Guid operationId, HttpRequest request, ICurrentAgent agent,
        ReplicaRepairService service, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var (fence, attemptId) = await FenceTargetAsync(operationId, request, agent, service, connections, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await S3MultipartGrantEndpoints.HeadCoreAsync(
            S3MultipartGrantEndpoints.ReplicaRepairTargetContext(fence, agent.Identity!, operationId, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            secrets, grants, s3, cancellationToken);
    }
    private static async Task<IResult> TargetReadAsync(Guid operationId, HttpRequest request, ICurrentAgent agent,
        ReplicaRepairService service, IStorageConnectionPlatformStore connections, ISecretProvider secrets,
        IAccessGrantAuditor auditor, S3UploadGrantStore grants, S3MultipartGrantClient s3, CancellationToken cancellationToken)
    {
        var (fence, attemptId) = await FenceTargetAsync(operationId, request, agent, service, connections, cancellationToken);
        if (fence.Result is not null) return await AgentStorageTransferEndpoints.RefuseAsync(auditor, fence.Refusal, fence.Result, cancellationToken);
        return await S3MultipartGrantEndpoints.ReadCoreAsync(
            S3MultipartGrantEndpoints.ReplicaRepairTargetContext(fence, agent.Identity!, operationId, attemptId,
                request.Headers[TaskStorageProtocol.KeyHeader].FirstOrDefault(), DateTimeOffset.UtcNow),
            secrets, auditor, grants, s3, cancellationToken);
    }

    private static async Task<IResult> RenewAsync(Guid operationId, ReplicaRepairLeaseRequest request, ICurrentAgent agent,
        ReplicaRepairService service, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty) return BackupTaskEndpoints.Invalid();
        var lease = await service.RenewForAgentAsync(agent.Identity!, operationId, request.LeaseToken, cancellationToken);
        return lease is null ? BackupTaskEndpoints.Mutation(BackupMutationResult.Conflict) : Results.Ok(lease);
    }

    private static async Task<IResult> PinAsync(Guid operationId, ReplicaRepairPinRequest request, ICurrentAgent agent,
        ReplicaRepairService service, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty || request.SourceReplicaId == Guid.Empty || string.IsNullOrWhiteSpace(request.TargetKey)) return BackupTaskEndpoints.Invalid();
        try { return BackupTaskEndpoints.Mutation(await service.PinForAgentAsync(agent.Identity!, operationId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> ProgressAsync(Guid operationId, ReplicaRepairProgressRequest request, ICurrentAgent agent,
        ReplicaRepairService service, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty) return BackupTaskEndpoints.Invalid();
        try { return BackupTaskEndpoints.Mutation(await service.ProgressForAgentAsync(agent.Identity!, operationId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> CleanupCheckAsync(Guid operationId, ReplicaRepairCleanupRequest request, ICurrentAgent agent,
        ReplicaRepairService service, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty) return BackupTaskEndpoints.Invalid();
        try
        {
            return Results.Ok(new ReplicaRepairCleanupResponse
            {
                Allowed = await service.CanCleanupForAgentAsync(agent.Identity!, operationId, request, cancellationToken)
            });
        }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> CompleteAsync(Guid operationId, ReplicaRepairCompletionRequest request, ICurrentAgent agent,
        ReplicaRepairService service, IGoogleDriveFileCatalog catalog, CancellationToken cancellationToken)
    {
        if (request.LeaseToken == Guid.Empty) return BackupTaskEndpoints.Invalid();
        var tenantId = agent.Identity!.TenantId.Value;
        try
        {
            return BackupTaskEndpoints.Mutation(await service.CompleteForAgentAsync(agent.Identity, operationId, request,
                (connectionId, key, record, token) => catalog.SaveAsync(tenantId, connectionId, key,
                    new GoogleDriveFileRecord(record.FileId, record.ParentFolderId, record.FileName, record.SizeBytes, record.Checksum, record.Md5Checksum), token),
                cancellationToken));
        }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> AccessAsync(Guid operationId, bool source, HttpRequest request, ICurrentAgent agent, ReplicaRepairService service,
        IStorageConnectionPlatformStore connections, ISecretProvider secrets, IAccessGrantAuditor auditor, GoogleDriveConnectionProviderFactory driveFactory, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader].FirstOrDefault(), out var lease) || lease == Guid.Empty)
            return Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing lease header." });

        var identity = agent.Identity!;
        var operation = source ? AccessGrantOperation.ReplicaRepairSource : AccessGrantOperation.ReplicaRepairTarget;
        if (await service.ResolveAccessAsync(identity, operationId, lease, source, cancellationToken) is not { } access)
            return await AgentStorageTransferEndpoints.RefuseAsync(auditor,
                new AccessGrantRefusal(AccessGrantRefusalReason.LeaseConflict, operation, identity.TenantId, identity.AgentId, null, null, operationId),
                Results.Conflict(new AgentApiError { Error = "lease_conflict", Message = "Invalid lease or storage access." }), cancellationToken);

        var connection = (await connections.FindAsync(access.ConnectionId, identity.TenantId, cancellationToken))?.Connection;
        if (connection is null || connection.TenantId != identity.TenantId || connection.ProviderType != access.StorageProvider || (!source && !connection.EffectiveEnabled))
            return await AgentStorageTransferEndpoints.RefuseAsync(auditor,
                new AccessGrantRefusal(AccessGrantRefusalReason.DestinationMismatch, operation, identity.TenantId, identity.AgentId, access.ConnectionId, null, operationId),
                Results.Conflict(new AgentApiError { Error = "storage_unavailable", Message = "The storage connection is not available." }), cancellationToken);

        var grant = ScopedAccessGrant.Create(operation, identity, connection, access.ObjectKey, null, operationId, lease,
            access.LeaseExpiresAt, DateTimeOffset.UtcNow);
        return await AgentStorageTransferEndpoints.ResolveAccessResponseAsync(request, grant, secrets, driveFactory, auditor, cancellationToken);
    }
}
