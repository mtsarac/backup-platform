using BackupPlatform.Application.Storage;
using BackupPlatform.Api.Flags;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Platform;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;

namespace BackupPlatform.Api.Endpoints;

public static class BackupArtifactEndpoints
{
    public static IEndpointRouteBuilder MapBackupArtifactEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup();
        tenant.MapGet("/backup-artifacts", ListAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).WithListQuery().Produces<PagedResult<BackupArtifactView>>();
        tenant.MapGet("/backup-artifacts/{artifactId:guid}", GetAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupArtifactView>();
        tenant.MapGet("/backup-artifacts/{artifactId:guid}/delete-check", CheckDeleteAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .RequireRateLimiting(AgentRateLimitOptions.Policies.DeletionCheck).Produces<BackupDeletionCheckView>();
        tenant.MapDelete("/backup-artifacts/{artifactId:guid}", DeleteAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupArtifactView>(StatusCodes.Status202Accepted);
        tenant.MapPost("/backup-artifacts/{artifactId:guid}/cancel-delete", CancelDeleteAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupArtifactView>();
        tenant.MapPost("/backup-artifacts/{artifactId:guid}/replicas/{replicaId:guid}/abandon-delete", AbandonDeleteAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupArtifactView>();
        tenant.MapPost("/backup-artifacts/{artifactId:guid}/replicas/{replicaId:guid}/retry-delete", RetryDeleteAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<BackupArtifactView>();
        if (endpoints.IsFeatureEnabled(Features.ReplicaRepair))
        {
            tenant.MapPost("/backup-artifacts/{artifactId:guid}/repairs", StartRepairAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<ReplicaRepairOperationView>(StatusCodes.Status202Accepted);
            tenant.MapGet("/backup-artifacts/{artifactId:guid}/repairs/{repairId:guid}", GetRepairAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<ReplicaRepairOperationView>();
            tenant.MapPost("/backup-artifacts/{artifactId:guid}/repairs/{repairId:guid}/cancel", CancelRepairAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<ReplicaRepairOperationView>();
            tenant.MapGet("/backup-artifacts/{artifactId:guid}/repairs", ListRepairsAsync).RequireAuthorization(AuthorizationPolicies.TenantAccess).Produces<ReplicaRepairOperationView[]>();
        }
        return endpoints;
    }

    private static async Task<IResult> ListAsync(Guid? jobId, Guid? agentId, string? state, DateTimeOffset? from, DateTimeOffset? to,
        [AsParameters] ListParams list, ITenantContext tenant, BackupArtifactService service, CancellationToken cancellationToken)
    {
        var listQuery = list.ToQuery();
        if (state is not null && state is not ("Available" or "DeletePending" or "Deleting" or "DeleteFailed" or "Deleted" or "Unverified"))
            return Results.BadRequest(new { error = "invalid_request", message = "Unknown artifact state." });
        if (from > to)
            return Results.BadRequest(new { error = "invalid_request", message = "From must not be later than to." });
        var query = new BackupArtifactQuery(listQuery, jobId, agentId, state, from?.ToUniversalTime(), to?.ToUniversalTime());
        return Results.Ok(await service.QueryAsync(tenant.TenantId!, query, cancellationToken));
    }

    private static async Task<IResult> GetAsync(Guid artifactId, ITenantContext tenant, BackupArtifactService service, IReplicaRepairPlatformStore repairs, CancellationToken cancellationToken)
    {
        var artifact = await service.GetAsync(tenant.TenantId!, artifactId, cancellationToken);
        if (artifact is null) return Results.NotFound();
        var refusals = ReplicationRefusalMerge.ByDestination(
            await repairs.ListRefusalsAsync(tenant.TenantId!, [artifact.Id], cancellationToken));
        return Results.Ok(ReplicationRefusalMerge.WithRefusals(artifact, refusals));
    }

    private static async Task<IResult> CheckDeleteAsync(Guid artifactId, ITenantContext tenant, BackupArtifactService service, CancellationToken cancellationToken)
    {
        var check = await service.CheckDeleteAsync(tenant.TenantId!, artifactId, cancellationToken);
        return check is null ? Results.NotFound() : Results.Ok(new BackupDeletionCheckView(BackupDeletionCheck.Code(check.Warning), check.Reason));
    }

    private static async Task<IResult> DeleteAsync(Guid artifactId, string? seenWarning, ITenantContext tenant, ICurrentUser user, BackupArtifactService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        BackupDeleteWarning? seen = seenWarning switch
        {
            null => BackupDeleteWarning.None,
            BackupDeletionCheck.LastBackupCode => BackupDeleteWarning.LastBackup,
            BackupDeletionCheck.OthersUnconfirmedCode => BackupDeleteWarning.OthersUnconfirmed,
            _ => null
        };
        if (seen is null) return Results.BadRequest(new { error = "invalid_request", message = "Unknown deletion warning." });
        var response = await service.RequestDeleteAsync(tenant.TenantId!, artifactId, actor.Value, cancellationToken, seen.Value);
        return response.Kind switch
        {
            BackupArtifactDeleteKind.Requested or BackupArtifactDeleteKind.AlreadyInProgress =>
                Results.Accepted($"/api/tenants/{tenant.TenantId!.Value}/backup-artifacts/{artifactId}", response.Artifact),
            BackupArtifactDeleteKind.AlreadyDeleted =>
                Results.Conflict(new { error = "already_deleted", message = "Every replica of this backup has already been deleted." }),
            BackupArtifactDeleteKind.NeededByRestorePath =>
                Results.Conflict(new { error = "needed_by_restore_path", reason = response.Reason, message = "A restorable backup path still needs this backup. Delete is refused until an alternative path covers the same restore window." }),
            BackupArtifactDeleteKind.WarningRequired =>
                Results.Conflict(new { error = BackupDeletionCheck.Code(response.Check!.Warning), reason = response.Check.Reason, message = "This deletion needs a warning that was not shown yet." }),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> CancelDeleteAsync(Guid artifactId, ITenantContext tenant, ICurrentUser user, BackupArtifactService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        var response = await service.CancelDeleteAsync(tenant.TenantId!, artifactId, cancellationToken, actor.Value);
        return response.Kind switch
        {
            BackupArtifactCancelKind.Restored => Results.Ok(response.Artifact),
            BackupArtifactCancelKind.NothingToCancel =>
                Results.Conflict(new { error = "not_cancellable", message = "The backup has no pending deletion to cancel, or its physical deletion has already started." }),
            BackupArtifactCancelKind.QuotaExceeded =>
                Results.Conflict(new { error = "restore_exceeds_quota", message = "Restoring the backup would exceed the storage quota. Free space first." }),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> AbandonDeleteAsync(Guid artifactId, Guid replicaId, ITenantContext tenant, ICurrentUser user, BackupArtifactService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        var response = await service.AbandonDeleteAsync(tenant.TenantId!, artifactId, replicaId, actor.Value, cancellationToken);
        return response.Kind switch
        {
            BackupReplicaAbandonKind.Abandoned => Results.Ok(response.Artifact),
            BackupReplicaAbandonKind.NotEligible => Results.Conflict(new { error = "not_abandonable" }),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> RetryDeleteAsync(Guid artifactId, Guid replicaId, ITenantContext tenant, ICurrentUser user, BackupArtifactService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        var response = await service.RetryDeleteAsync(tenant.TenantId!, artifactId, replicaId, actor.Value, cancellationToken);
        return response.Kind switch
        {
            BackupReplicaRetryKind.Retried => Results.Ok(response.Artifact),
            BackupReplicaRetryKind.NotEligible => Results.Conflict(new { error = "not_retryable" }),
            _ => Results.NotFound()
        };
    }

    private static async Task<IResult> StartRepairAsync(
        Guid artifactId,
        StartReplicaRepairRequest request,
        ITenantContext tenant,
        ICurrentUser user,
        ReplicaRepairService service,
        BackupPlatform.Api.Backups.AutomaticReplicaRepairWorker? worker,
        CancellationToken cancellationToken)
    {
        var result = await service.StartRepairAsync(tenant.TenantId!, artifactId, request, user.UserId?.Value, cancellationToken);
        if (!result.Success)
        {
            return result.Code switch
            {
                "artifact_not_found" or "storage_connection_not_found" =>
                    Results.NotFound(new { error = result.Code, message = result.Message }),
                ReplicaRepairFailureCodes.AlreadyVerified or "repair_already_in_progress" or ReplicaRepairFailureCodes.ArtifactExpired or "artifact_deleted" or WorkspaceFenceRefusal.StorageMoving =>
                    Results.Conflict(new { error = result.Code, message = result.Message }),
                "unauthorized_destination" or "storage_connection_disabled" =>
                    Results.BadRequest(new { error = result.Code, message = result.Message }),
                ReplicaRepairFailureCodes.NoVerifiedSourceAvailable or BackupAdmissionDenialCodes.QuotaExceeded
                    or BackupAdmissionDenialCodes.SubscriptionRequired =>
                    Results.UnprocessableEntity(new { error = result.Code, message = result.Message }),
                _ => Results.BadRequest(new { error = result.Code ?? "repair_failed", message = result.Message ?? "Failed to start replica repair." })
            };
        }
        worker?.TriggerScan();
        return Results.Accepted($"/api/tenants/{tenant.TenantId!.Value}/backup-artifacts/{artifactId}/repairs/{result.Operation!.Id}", result.Operation);
    }

    private static async Task<IResult> GetRepairAsync(
        Guid artifactId,
        Guid repairId,
        ITenantContext tenant,
        ReplicaRepairService service,
        CancellationToken cancellationToken)
    {
        var operation = await service.GetRepairAsync(tenant.TenantId!, artifactId, repairId, cancellationToken);
        return operation is null ? Results.NotFound() : Results.Ok(operation);
    }

    private static async Task<IResult> CancelRepairAsync(
        Guid artifactId,
        Guid repairId,
        ITenantContext tenant,
        ReplicaRepairService service,
        CancellationToken cancellationToken)
    {
        var success = await service.CancelRepairAsync(tenant.TenantId!, artifactId, repairId, cancellationToken);
        var operation = await service.GetRepairAsync(tenant.TenantId!, artifactId, repairId, cancellationToken);
        if (success) return Results.Ok(operation);
        return operation is null
            ? Results.NotFound(new { error = "repair_not_found", message = "Repair operation not found." })
            : Results.Conflict(new { error = "repair_already_finished", message = "The repair has already finished." });
    }

    private static async Task<IResult> ListRepairsAsync(
        Guid artifactId,
        ITenantContext tenant,
        ReplicaRepairService service,
        CancellationToken cancellationToken)
    {
        var list = await service.ListRepairsAsync(tenant.TenantId!, artifactId, cancellationToken);
        return list is null ? Results.NotFound() : Results.Ok(list);
    }
}
