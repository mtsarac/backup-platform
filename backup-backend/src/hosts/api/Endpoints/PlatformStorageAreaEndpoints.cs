using BackupPlatform.Api.Security;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Identity;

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
    public bool? Enabled { get; init; }
    public StorageAreaMountCheckRequest? MountCheck { get; init; }
}

public sealed record StorageAreaListResponse(IReadOnlyList<StorageAreaView> Items);

public static class PlatformStorageAreaEndpoints
{
    public static IEndpointRouteBuilder MapPlatformStorageAreaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var platform = endpoints.MapGroup("/api/platform/storage/areas").RequireAuthorization(AuthorizationPolicies.PlatformAdmin);
        platform.MapGet("", ListAsync).Produces<StorageAreaListResponse>();
        platform.MapPost("", CreateAsync).Produces<StorageAreaView>(StatusCodes.Status201Created);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(StorageAreaAdministrationService service, CancellationToken cancellationToken) =>
        Results.Ok(new StorageAreaListResponse(await service.ListAsync(cancellationToken)));

    private static async Task<IResult> CreateAsync(
        StorageAreaRequest? request, ICurrentUser user, StorageAreaAdministrationService service, CancellationToken cancellationToken)
    {
        if (user.UserId is not { } actor) return Results.Unauthorized();
        var creation = await service.CreateAsync(
            request?.Name, request?.RootDirectory, request?.ReservedFreeBytes, request?.Enabled,
            request?.MountCheck?.Required, request?.MountCheck?.Source, actor, cancellationToken);
        return creation is { Outcome: StorageAreaOutcome.Created, Area: { } area }
            ? Results.Json(await service.ViewAsync(area, cancellationToken), statusCode: StatusCodes.Status201Created)
            : Failure(creation);
    }

    private static IResult Failure(StorageAreaCreation creation)
    {
        if (creation.Outcome == StorageAreaOutcome.InvalidRequest)
            return Results.BadRequest(new { error = "invalid_request", field = creation.Field, code = creation.Code });
        var error = creation.Outcome switch
        {
            StorageAreaOutcome.InvalidPath => "invalid_path",
            StorageAreaOutcome.PathNotDirectory => "path_not_directory",
            StorageAreaOutcome.PathNotWritable => "path_not_writable",
            StorageAreaOutcome.PathOverlaps => "path_overlaps",
            StorageAreaOutcome.NameTaken => "name_taken",
            StorageAreaOutcome.RootTaken => "root_taken",
            StorageAreaOutcome.MountMismatch => "mount_mismatch",
            _ => "invalid_request"
        };
        var body = new { error, field = creation.Field };
        return creation.Outcome is StorageAreaOutcome.NameTaken or StorageAreaOutcome.RootTaken
            ? Results.Conflict(body)
            : Results.BadRequest(body);
    }
}
