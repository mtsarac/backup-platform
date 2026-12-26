using BackupPlatform.Api.Security;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Identity;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Endpoints;

public sealed class StorageAreaMountCheckRequest
{
    public bool? Required { get; init; }
    public string? Source { get; init; }
}

public sealed class StorageAreaRequest
{
    public string? Name { get; init; }
    public string? RootDirectory { get; init; }
    public long? ReservedFreeBytes { get; init; }
    public bool? ClearReservedFreeBytes { get; init; }
    public bool? Enabled { get; init; }
    public StorageAreaMountCheckRequest? MountCheck { get; init; }
}

public sealed record StorageAreaListResponse(IReadOnlyList<StorageAreaView> Items);

public sealed record StorageAreaMountedFolderListResponse(IReadOnlyList<StorageAreaMountedFolderView> Items);

public sealed record StorageAreaWorkspaceListResponse(IReadOnlyList<StorageAreaWorkspaceView> Items);

public sealed record StorageAreaAssignmentResponse(int AssignedWorkspaces);

public static class PlatformStorageAreaEndpoints
{
    public static IEndpointRouteBuilder MapPlatformStorageAreaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform/storage/areas").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("", ListAsync).Produces<StorageAreaListResponse>();
        platform.MapGet("/mounted-folders", MountedFolders).Produces<StorageAreaMountedFolderListResponse>();
        platform.MapPost("", CreateAsync).Produces<StorageAreaView>(StatusCodes.Status201Created);
        platform.MapGet("/{areaId:guid}", GetAsync).Produces<StorageAreaView>();
        platform.MapPut("/{areaId:guid}", UpdateAsync).Produces<StorageAreaView>();
        platform.MapDelete("/{areaId:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent);
        platform.MapGet("/{areaId:guid}/workspaces", WorkspacesAsync).Produces<StorageAreaWorkspaceListResponse>();
        platform.MapPost("/{areaId:guid}/workspaces/assign-unbound", AssignUnboundAsync).Produces<StorageAreaAssignmentResponse>();
        platform.MapPut("/{areaId:guid}/workspaces/{workspaceId:guid}", AssignAsync).Produces<StorageAreaAssignmentResponse>();
        return endpoints;
    }

    private static async Task<IResult> ListAsync(StorageAreaAdministrationService service, CancellationToken cancellationToken) =>
        Results.Ok(new StorageAreaListResponse(await service.ListAsync(cancellationToken)));

    private static async Task<IResult> MountedFolders(StorageAreaMountedFolderDiscovery discovery, CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(new StorageAreaMountedFolderListResponse(await discovery.ListAsync(cancellationToken)));
        }
        catch (StorageAreaMountInfoException) { return MountInfoUnavailable(); }
    }

    private static IResult MountInfoUnavailable() =>
        Results.Json(new { error = "mount_info_unavailable", message = "Could not read the container mount table." },
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> GetAsync(Guid areaId, StorageAreaAdministrationService service, CancellationToken cancellationToken)
    {
        var area = await service.FindAsync(areaId, cancellationToken);
        return area is null ? NotFound() : Results.Ok(await service.ViewAsync(area, cancellationToken));
    }

    private static async Task<IResult> CreateAsync(
        StorageAreaRequest? request, ICurrentUser user, StorageAreaAdministrationService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        StorageAreaCreation creation;
        try
        {
            creation = await service.CreateAsync(
                request?.Name, request?.RootDirectory, request?.ReservedFreeBytes, request?.Enabled,
                request?.MountCheck?.Required, request?.MountCheck?.Source, actor, cancellationToken);
        }
        catch (StorageAreaMountInfoException) { return MountInfoUnavailable(); }
        return creation is { Outcome: StorageAreaOutcome.Created, Area: { } area }
            ? Results.Json(await service.ViewAsync(area, cancellationToken), statusCode: StatusCodes.Status201Created)
            : Failure(creation);
    }

    private static async Task<IResult> UpdateAsync(
        Guid areaId, StorageAreaRequest? request, ICurrentUser user, StorageAreaAdministrationService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        var edit = new StorageAreaEdit(
            request?.Name, request?.RootDirectory, request?.ReservedFreeBytes, request?.Enabled,
            request?.ClearReservedFreeBytes == true,
            request?.MountCheck is not null, request?.MountCheck?.Required, request?.MountCheck?.Source);
        StorageAreaCreation update;
        try
        {
            update = await service.UpdateAsync(areaId, edit, actor, cancellationToken);
        }
        catch (StorageAreaMountInfoException) { return MountInfoUnavailable(); }
        return update is { Outcome: StorageAreaOutcome.Updated, Area: { } area }
            ? Results.Ok(await service.ViewAsync(area, cancellationToken))
            : Failure(update);
    }

    private static async Task<IResult> DeleteAsync(
        Guid areaId, ICurrentUser user, StorageAreaAdministrationService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        var deletion = await service.DeleteAsync(areaId, actor, cancellationToken);
        return deletion.Outcome == StorageAreaOutcome.Deleted ? Results.NoContent() : Failure(deletion);
    }

    private static async Task<IResult> WorkspacesAsync(
        Guid areaId, StorageAreaAdministrationService service, CancellationToken cancellationToken)
    {
        var workspaces = await service.WorkspacesAsync(areaId, cancellationToken);
        return workspaces is null
            ? NotFound()
            : Results.Ok(new StorageAreaWorkspaceListResponse(workspaces));
    }

    private static async Task<IResult> AssignUnboundAsync(
        Guid areaId, ICurrentUser user, StorageAreaAssignmentService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        return Assignment(await service.AssignUnboundAsync(areaId, actor, cancellationToken));
    }

    private static async Task<IResult> AssignAsync(
        Guid areaId, Guid workspaceId, ICurrentUser user, StorageAreaAssignmentService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        return Assignment(await service.AssignAsync(areaId, new TenantId(workspaceId), actor, cancellationToken));
    }

    private static IResult Assignment(StorageAreaAssignmentResult result) => result.Outcome switch
    {
        StorageAreaAssignmentOutcome.Assigned => Results.Ok(new StorageAreaAssignmentResponse(result.AssignedWorkspaces)),
        StorageAreaAssignmentOutcome.AreaNotFound => NotFound(),
        StorageAreaAssignmentOutcome.WorkspaceNotFound => Results.NotFound(new { error = "workspace_not_found" }),
        StorageAreaAssignmentOutcome.AreaDisabled => Results.Conflict(new { error = "area_disabled" }),
        _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
    };

    private static IResult NotFound() => Results.NotFound(new { error = "area_not_found" });

    private static IResult Failure(StorageAreaCreation change)
    {
        if (change.Outcome == StorageAreaOutcome.InvalidRequest)
            return Results.BadRequest(new { error = "invalid_request", field = change.Field, code = change.Code });
        if (change.Outcome == StorageAreaOutcome.AreaNotFound) return NotFound();
        var error = change.Outcome switch
        {
            StorageAreaOutcome.PathNotAllowed => "path_not_allowed",
            StorageAreaOutcome.InvalidPath => "invalid_path",
            StorageAreaOutcome.PathNotDirectory => "path_not_directory",
            StorageAreaOutcome.PathNotWritable => "path_not_writable",
            StorageAreaOutcome.PathOverlaps => "path_overlaps",
            StorageAreaOutcome.NameTaken => "name_taken",
            StorageAreaOutcome.RootTaken => "root_taken",
            StorageAreaOutcome.MountMismatch => "mount_mismatch",
            StorageAreaOutcome.AreaHasWorkspaces => "area_has_workspaces",
            StorageAreaOutcome.AreaHasPendingMove => "area_has_pending_move",
            _ => "invalid_request"
        };
        var body = new { error, field = change.Field };
        return change.Outcome is StorageAreaOutcome.NameTaken or StorageAreaOutcome.RootTaken or StorageAreaOutcome.AreaHasWorkspaces
            or StorageAreaOutcome.AreaHasPendingMove
            ? Results.Conflict(body)
            : Results.BadRequest(body);
    }
}
