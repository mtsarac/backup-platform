using System.Buffers;
using System.Security.Cryptography;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Api.Endpoints;

/// <summary>
/// The read side of the central destination: an agent restoring a central replica streams it from the platform instead of a mounted filesystem.
/// The tenant and the object come only from the agent identity and the restore operation it leases, never from the request, and the bytes are
/// checked against the evidence the platform recorded when it stored them before the last block is released.
/// </summary>
public static class CentralDownloadEndpoints
{
    private const int Block = 256 * 1024;

    public static IEndpointRouteBuilder MapCentralDownloadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/agent/restore-tasks/{attemptId:guid}/central")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol())
            .RequireAuthorization(AuthorizationPolicies.Agent);
        group.MapGet("/metadata", MetadataAsync);
        group.MapGet("/content", ContentAsync);
        return endpoints;
    }

    private static IResult Refuse(string error, string message, int status = StatusCodes.Status409Conflict) =>
        Results.Json(new AgentApiError { Error = error, Message = message }, statusCode: status);

    private static async Task<(IResult? Refusal, BackupReplica? Replica, IStorageProvider? Storage)> FenceAsync(
        Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore restores, IDownloadPlatformStore downloads,
        IBackupStorageResolver storages, CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return (Results.Unauthorized(), null, null);
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || !Guid.TryParse(request.Headers[TaskStorageProtocol.RestoreHeader], out var operationId))
            return (Refuse("invalid_request", "Missing lease or operation header.", StatusCodes.Status400BadRequest), null, null);
        var tenant = agent.Identity.TenantId;
        var operation = await restores.GetAsync(tenant, operationId, cancellationToken);
        if (operation is null || operation.AgentId != agent.Identity.AgentId || operation.CurrentAttempt.Id != attemptId
            || !operation.CurrentAttempt.HasLease(lease, DateTimeOffset.UtcNow))
            return (Refuse("lease_conflict", "The restore attempt lease is invalid."), null, null);
        if (operation.SourceAccess != RestoreSourceAccess.CentralStorage)
            return (Refuse("source_inaccessible", "The restore source is not central storage."), null, null);
        var artifact = await downloads.GetArtifactAsync(tenant, operation.ArtifactId, cancellationToken);
        var replica = artifact?.Replicas.SingleOrDefault(candidate => candidate.Id == operation.ReplicaId);
        if (replica is not { StorageProvider: "central", VerificationState: "Verified", Status: BackupReplicaStatus.Available })
            return (Refuse("source_inaccessible", "The replica is not an available verified central copy."), null, null);
        var storage = storages.Resolve(tenant, "central", "central");
        return storage is null
            ? (Refuse(CentralUploadErrors.Unavailable, "Central storage is not available for this tenant.", StatusCodes.Status503ServiceUnavailable), null, null)
            : (null, replica, storage);
    }

    private static async Task<IResult> MetadataAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore restores,
        IDownloadPlatformStore downloads, IBackupStorageResolver storages, CancellationToken cancellationToken)
    {
        var (refusal, replica, storage) = await FenceAsync(attemptId, request, agent, restores, downloads, storages, cancellationToken);
        if (refusal is not null) return refusal;
        var stored = await storage!.GetMetadataAsync(new StorageObjectKey(replica!.Key), cancellationToken);
        if (stored is null) return Results.NotFound();
        return stored.SizeBytes == replica.SizeBytes
            ? Results.Ok(new CentralUploadResponse(replica.Key, replica.SizeBytes, replica.Checksum))
            : Refuse("replica_changed", "The stored object differs from what was published.");
    }

    private static async Task<IResult> ContentAsync(Guid attemptId, HttpRequest request, HttpResponse response, ICurrentAgent agent, IRestorePlatformStore restores,
        IDownloadPlatformStore downloads, IBackupStorageResolver storages, CancellationToken cancellationToken)
    {
        var (refusal, replica, storage) = await FenceAsync(attemptId, request, agent, restores, downloads, storages, cancellationToken);
        if (refusal is not null) return refusal;
        var key = new StorageObjectKey(replica!.Key);
        var stored = await storage!.GetMetadataAsync(key, cancellationToken);
        if (stored is null) return Results.NotFound();
        if (stored.SizeBytes != replica.SizeBytes) return Refuse("replica_changed", "The stored object differs from what was published.");

        Stream source;
        try { source = await storage.OpenReadAsync(key, cancellationToken); }
        catch (StorageException) { return Results.NotFound(); }
        await using (source)
        {
            response.ContentType = "application/octet-stream";
            response.ContentLength = replica.SizeBytes;
            response.Headers.CacheControl = "no-store";
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var current = ArrayPool<byte>.Shared.Rent(Block);
            var next = ArrayPool<byte>.Shared.Rent(Block);
            try
            {
                long total = 0;
                var length = await FillAsync(source, current, cancellationToken);
                while (length > 0)
                {
                    hash.AppendData(current, 0, length);
                    total += length;
                    var nextLength = await FillAsync(source, next, cancellationToken);
                    if (nextLength == 0)
                    {
                        // The last block is held back until the whole object has been checked against the recorded evidence: a mismatch aborts the response.
                        var intact = total == replica.SizeBytes
                            && string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), replica.Checksum, StringComparison.OrdinalIgnoreCase);
                        if (!intact) { request.HttpContext.Abort(); return Results.Empty; }
                    }
                    await response.Body.WriteAsync(current.AsMemory(0, length), cancellationToken);
                    (current, next) = (next, current);
                    length = nextLength;
                }
                return Results.Empty;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(current);
                ArrayPool<byte>.Shared.Return(next);
            }
        }
    }

    private static async Task<int> FillAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        var filled = 0;
        while (filled < Block)
        {
            var read = await source.ReadAsync(buffer.AsMemory(filled, Block - filled), cancellationToken);
            if (read == 0) break;
            filled += read;
        }
        return filled;
    }
}
