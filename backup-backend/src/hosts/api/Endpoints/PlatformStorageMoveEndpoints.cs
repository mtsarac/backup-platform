using System.Text.Json;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Endpoints;

public sealed class WorkspaceMoveRequest
{
    public Guid WorkspaceId { get; init; }
    public Guid TargetAreaId { get; init; }
    public bool MaintenanceConfirmed { get; init; }
}

public sealed record WorkspaceMoveRequestResponse(Guid MoveId, string State);

public sealed record WorkspaceMoveRetryResponse(string Outcome);

public sealed record WorkspaceMoveView(
    Guid Id, Guid WorkspaceId, Guid SourceAreaId, Guid TargetAreaId,
    string State, string Phase, string CleanupState,
    long TotalBytes, long CopiedBytes, long VerifiedBytes, long ReservedBytes,
    int AttemptCount, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt, DateTimeOffset? CommittedAt, DateTimeOffset? CompletedAt);

public static class PlatformStorageMoveEndpoints
{
    public static IEndpointRouteBuilder MapPlatformStorageMoveEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var moves = endpoints.MapGroup("/api/platform/storage/moves").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        moves.MapPost("", RequestAsync).Produces<WorkspaceMoveRequestResponse>(StatusCodes.Status202Accepted);
        moves.MapGet("/{moveId:guid}", GetAsync).Produces<WorkspaceMoveView>();
        moves.MapPost("/{moveId:guid}/retry-cleanup", RetryCleanupAsync).Produces<WorkspaceMoveRetryResponse>(StatusCodes.Status202Accepted);
        return endpoints;
    }

    private static async Task<IResult> RequestAsync(
        WorkspaceMoveRequest? request, ICurrentUser user, WorkspaceMoveEngine engine, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        if (request is null || request.WorkspaceId == Guid.Empty || request.TargetAreaId == Guid.Empty)
            return Results.BadRequest(new { error = "invalid_request" });
        var result = await engine.StartAsync(
            new TenantId(request.WorkspaceId), request.TargetAreaId, actor, request.MaintenanceConfirmed, cancellationToken);
        if (result.Outcome == WorkspaceMoveOutcome.Started)
            return Results.Accepted($"/api/platform/storage/moves/{result.MoveId:D}",
                new WorkspaceMoveRequestResponse(result.MoveId, State(WorkspaceMoveState.Pending)));
        var status = result.Code switch
        {
            WorkspaceMoveCodes.MaintenanceNotConfirmed => StatusCodes.Status400BadRequest,
            WorkspaceMoveCodes.AreaNotFound => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status409Conflict
        };
        var body = new Dictionary<string, object?> { ["error"] = result.Code };
        if (result.MoveId != Guid.Empty) body["moveId"] = result.MoveId;
        return Results.Json(body, statusCode: status);
    }

    private static async Task<IResult> GetAsync(Guid moveId, WorkspaceMoveEngine engine, CancellationToken cancellationToken)
    {
        var move = await engine.FindAsync(moveId, cancellationToken);
        return move is null ? Results.NotFound(new { error = "move_not_found" }) : Results.Ok(ToView(move));
    }

    private static async Task<IResult> RetryCleanupAsync(
        Guid moveId, ICurrentUser user, WorkspaceMoveEngine engine, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        return (await engine.RetryCleanupAsync(moveId, actor, cancellationToken)) switch
        {
            WorkspaceMoveRetryOutcome.Retried => Results.Accepted(value: new WorkspaceMoveRetryResponse("retried")),
            WorkspaceMoveRetryOutcome.AlreadyCleaned => Results.Ok(new WorkspaceMoveRetryResponse("already_cleaned")),
            WorkspaceMoveRetryOutcome.NotFound => Results.NotFound(new { error = "move_not_found" }),
            _ => Results.Conflict(new { error = "move_not_retryable" })
        };
    }

    private static WorkspaceMoveView ToView(WorkspaceMove move) => new(
        move.Id, move.TenantId.Value, move.SourceAreaId, move.TargetAreaId,
        State(move.State), move.Phase, State(move.CleanupState),
        move.TotalBytes, move.CopiedBytes, move.VerifiedBytes, move.ReservedBytes,
        move.AttemptCount, move.LastError, move.CreatedAt, move.UpdatedAt,
        move.PublishedAt, move.CommittedAt, move.CompletedAt);

    private static string State<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
