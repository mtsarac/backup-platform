using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Restores;
using BackupPlatform.Api.Storage;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Api.Endpoints;

internal sealed record RestoreRead(
    IResult? Refusal,
    AccessGrantRefusalReason? Reason = null,
    RestoreOperation? Operation = null,
    Guid? OperationId = null,
    Guid Lease = default,
    int Part = 0,
    BackupArtifact? Artifact = null,
    BackupReplica? Replica = null)
{
    public IResult Refuse(string error, string message) => RestoreReadFence.Conflict(error, $"Part {Part}: {message}");
}

internal static class RestoreReadFence
{
    public static IResult Conflict(string error, string message) =>
        Results.Json(new AgentApiError { Error = error, Message = message }, statusCode: StatusCodes.Status409Conflict);

    public static async Task<RestoreRead> OpenAsync(Guid attemptId, HttpRequest request, ICurrentAgent agent, IRestorePlatformStore restores,
        IDownloadPlatformStore downloads, IAccessGrantAuditor auditor, CancellationToken cancellationToken)
    {
        if (agent.Identity is null) return new(Results.Unauthorized());
        if (!Guid.TryParse(request.Headers[TaskStorageProtocol.LeaseHeader], out var lease) || lease == Guid.Empty
            || !Guid.TryParse(request.Headers[TaskStorageProtocol.RestoreHeader], out var operationId)
            || !Guid.TryParse(request.Headers[TaskStorageProtocol.ArtifactHeader], out var artifactId))
            return new(Results.BadRequest(new AgentApiError { Error = "invalid_request", Message = "Missing lease, operation or artifact header." }));
        var tenant = agent.Identity.TenantId;
        var now = DateTimeOffset.UtcNow;
        var operation = await restores.GetAsync(tenant, operationId, cancellationToken);
        if (operation is null || operation.AgentId != agent.Identity.AgentId || operation.CurrentAttempt.Id != attemptId
            || !operation.CurrentAttempt.HasLease(lease, now))
            return new(Conflict("lease_conflict", "The restore attempt lease is invalid."),
                operation?.CurrentAttempt is { } attempt && attempt.Id == attemptId && attempt.LeaseToken == lease && attempt.LeaseExpiresAt <= now
                    ? AccessGrantRefusalReason.Expiry
                    : AccessGrantRefusalReason.LeaseConflict,
                operation, operationId, lease);
        if (operation.ReadSource(artifactId) is not { } source)
        {
            await auditor.RefusedAsync(new AccessGrantRefusal(AccessGrantRefusalReason.DestinationMismatch, AccessGrantOperation.Restore,
                tenant, agent.Identity.AgentId, null, null, operationId), cancellationToken);
            return new(Conflict("not_part_of_restore", "The artifact is not a part of this restore."), null, operation, operationId, lease);
        }
        var read = new RestoreRead(null, Operation: operation, OperationId: operationId, Lease: lease, Part: source.Ordinal);
        var artifact = await downloads.GetArtifactAsync(tenant, source.ArtifactId, cancellationToken);
        var replica = artifact?.Replicas.SingleOrDefault(candidate => candidate.Id == source.ReplicaId);
        return replica is null || replica.VerificationState != "Verified" || !(replica.Status == BackupReplicaStatus.Available
                || replica.Status == BackupReplicaStatus.DeletePending && operation.Pins.Any(pin => pin.IsActive && pin.ReplicaId == replica.Id))
            ? read with { Refusal = read.Refuse("source_inaccessible", "The copy of this part is not a readable verified copy."), Reason = AccessGrantRefusalReason.DestinationMismatch }
            : read with { Artifact = artifact, Replica = replica };
    }
}
