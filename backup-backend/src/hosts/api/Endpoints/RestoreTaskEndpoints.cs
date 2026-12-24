using BackupPlatform.Domain.Restores;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Restores;
using BackupPlatform.Application.Storage;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using Microsoft.AspNetCore.Mvc;

namespace BackupPlatform.Api.Endpoints;

public static class RestoreTaskEndpoints
{
    public static IEndpointRouteBuilder MapRestoreTaskEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var restores = endpoints.MapGroup("/api/agent/restores/{attemptId:guid}")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol(), new RequestSizeLimitAttribute(RestoreOperation.MaxResultJsonLength + 4 * 1024))
            .RequireAuthorization(AuthorizationPolicies.Agent);
        restores.MapPost("/start", StartAsync);
        restores.MapPost("/lease", RenewAsync);
        restores.MapPost("/progress", ProgressAsync);
        restores.MapPost("/complete", CompleteAsync);
        endpoints.MapGroup("/api/agent/restore-cleanups/{operationId:guid}")
            .WithMetadata(new AgentApiEndpoint(), new RequiresAgentProtocol(), new RequestSizeLimitAttribute(4 * 1024))
            .RequireAuthorization(AuthorizationPolicies.Agent)
            .MapPost("/complete", CompleteCleanupAsync);
        return endpoints;
    }

    private static async Task<IResult> StartAsync(Guid attemptId, BackupTaskStartRequest request, ICurrentAgent agent, RestoreService service,
        IWorkspaceOperationGate gate, CancellationToken cancellationToken)
    {
        await using var workspaceOperation = await gate.TryEnterAsync(agent.Identity!.TenantId, cancellationToken);
        if (workspaceOperation is null) return BackupTaskEndpoints.StorageMoving();
        try { return Lease(await service.StartAttemptAsync(agent.Identity!, attemptId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> RenewAsync(Guid attemptId, BackupTaskLeaseRequest request, ICurrentAgent agent, RestoreService service,
        IWorkspaceOperationGate gate, CancellationToken cancellationToken)
    {
        await using var workspaceOperation = await gate.TryEnterAsync(agent.Identity!.TenantId, cancellationToken);
        if (workspaceOperation is null) return BackupTaskEndpoints.StorageMoving();
        try { return Lease(await service.RenewLeaseAsync(agent.Identity!, attemptId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> ProgressAsync(Guid attemptId, BackupTaskProgressRequest request, ICurrentAgent agent, RestoreService service, CancellationToken cancellationToken)
    {
        try { return BackupTaskEndpoints.Mutation(await service.ReportProgressAsync(agent.Identity!, attemptId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> CompleteAsync(Guid attemptId, RestoreTaskCompletionRequest request, ICurrentAgent agent, RestoreService service, CancellationToken cancellationToken)
    {
        try { return BackupTaskEndpoints.Mutation(await service.CompleteAsync(agent.Identity!, attemptId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static async Task<IResult> CompleteCleanupAsync(Guid operationId, RestoreCleanupCompletionRequest request, ICurrentAgent agent, RestoreService service, CancellationToken cancellationToken)
    {
        try { return BackupTaskEndpoints.Mutation(await service.CompleteCleanupAsync(agent.Identity!, operationId, request, cancellationToken)); }
        catch (ArgumentException) { return BackupTaskEndpoints.Invalid(); }
    }

    private static IResult Lease(RestoreLeaseOutcome outcome) => outcome.Result == BackupMutationResult.Accepted
        ? Results.Ok(new BackupTaskLeaseResponse { LeaseExpiresAt = outcome.LeaseExpiresAt!.Value, CancellationRequested = outcome.CancellationRequested })
        : BackupTaskEndpoints.Mutation(outcome.Result);
}
