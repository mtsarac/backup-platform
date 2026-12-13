using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Api.Security;
using BackupPlatform.Application.Identity;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;

namespace BackupPlatform.Api.Endpoints;

public sealed record LocalDiskResponse(
    Guid Id, string Name, Guid AgentId, string Path, long? TotalBytes, long? FreeBytes, string CapacityStatus);

public sealed record CreateLocalDiskRequest(string? Name, string? Path);

public static class LocalDiskEndpoints
{
    public static IEndpointRouteBuilder MapLocalDiskEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup();
        tenant.MapGet("/agents/{agentId:guid}/local-disks", ListAsync)
            .RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .Produces<LocalDiskResponse[]>();
        tenant.MapPost("/agents/{agentId:guid}/local-disks", CreateAsync)
            .RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .Produces<LocalDiskResponse>(StatusCodes.Status201Created);
        tenant.MapDelete("/agents/{agentId:guid}/local-disks/{diskId:guid}", DeleteAsync)
            .RequireAuthorization(AuthorizationPolicies.TenantAccess);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        Guid agentId, ITenantContext tenant, IStorageConnectionStore store, StorageCapacityProbeService capacity,
        CancellationToken cancellationToken)
    {
        var records = await store.ListAsync(tenant.TenantId!, cancellationToken);
        if (records is null) return Results.NotFound();
        var disks = new List<LocalDiskResponse>();
        foreach (var record in records.Where(record => BelongsTo(record.Connection, agentId)))
        {
            disks.Add(await ToResponseAsync(tenant, agentId, record.Connection, capacity, cancellationToken));
        }
        return Results.Ok(disks);
    }

    private static async Task<IResult> CreateAsync(
        Guid agentId, CreateLocalDiskRequest? request, ITenantContext tenant, ICurrentUser user,
        ICentralAuthorizationService centralAuth, AgentConnectivityQueryService agents,
        StorageConnectionService service, StorageCapacityProbeService capacity, CancellationToken cancellationToken)
    {
        if (await agents.GetAsync(tenant.TenantId!, new AgentId(agentId), cancellationToken) is null)
        {
            return Results.NotFound(new { error = "agent_not_found" });
        }
        if (string.IsNullOrWhiteSpace(request?.Name))
        {
            return Results.BadRequest(new { error = "invalid_request", field = "name", code = "required" });
        }
        if (!StorageProviderTypes.IsFolderTarget(request.Path))
        {
            return Results.BadRequest(new { error = "invalid_request", field = "path", code = "invalid_value" });
        }
        try
        {
            var scope = await ScopeAsync(tenant, user, centralAuth, cancellationToken);
            var configuration = new Dictionary<string, string>
            {
                ["agentId"] = agentId.ToString("D"),
                ["volume"] = request.Path
            };
            var result = await service.CreateAsync(scope, tenant.TenantId!,
                new CreateStorageConnectionCommand(StorageProviderTypes.Local, request.Name, null, null, configuration, null),
                user.UserId!, cancellationToken);
            if (!result.Succeeded)
            {
                return Failure(result.Outcome, result.Code);
            }
            return Results.Json(await ToResponseAsync(tenant, agentId, result.Value!, capacity, cancellationToken), statusCode: StatusCodes.Status201Created);
        }
        catch (InvalidStorageConnectionException exception)
        {
            return Results.BadRequest(new { error = "invalid_request", field = exception.Field, code = exception.Code });
        }
    }

    private static async Task<IResult> DeleteAsync(
        Guid agentId, Guid diskId, ITenantContext tenant, ICurrentUser user,
        ICentralAuthorizationService centralAuth, IStorageConnectionStore store,
        StorageConnectionService service, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(diskId, tenant.TenantId, cancellationToken);
        if (record is null || !BelongsTo(record.Connection, agentId))
        {
            return Results.NotFound(new { error = "local_disk_not_found" });
        }
        var scope = await ScopeAsync(tenant, user, centralAuth, cancellationToken);
        var result = await service.DeleteAsync(scope, diskId, user.UserId!, cancellationToken);
        return result.Succeeded ? Results.NoContent() : Failure(result.Outcome, result.Code);
    }

    private static bool BelongsTo(StorageConnection connection, Guid agentId) =>
        connection.ProviderType == StorageProviderTypes.Local
        && Guid.TryParse(connection.Configuration.GetValueOrDefault("agentId"), out var owner) && owner == agentId;

    private static async Task<StorageScope> ScopeAsync(
        ITenantContext tenant, ICurrentUser user, ICentralAuthorizationService centralAuth, CancellationToken cancellationToken)
    {
        var isPlatformAdmin = user.UserId is { } userId && await centralAuth.IsPlatformAdminAsync(userId, cancellationToken);
        return StorageScope.Tenant(tenant.TenantId!, canManage: true,
            isPlatformAdmin ? AuditActorKind.PlatformAdmin : AuditActorKind.UserAdmin);
    }

    private static async Task<LocalDiskResponse> ToResponseAsync(
        ITenantContext tenant, Guid agentId, StorageConnection connection, StorageCapacityProbeService capacity, CancellationToken cancellationToken)
    {
        var measured = await capacity.GetTenantCapacityAsync(tenant.TenantId!, connection.Id, cancellationToken);
        return new LocalDiskResponse(connection.Id, connection.Name, agentId,
            connection.Configuration.GetValueOrDefault("volume") ?? "",
            measured?.TotalBytes, measured?.FreeBytes, measured?.Status ?? StorageCapacityStatus.CapacityUnavailable);
    }

    private static async Task<LocalDiskResponse> ToResponseAsync(
        ITenantContext tenant, Guid agentId, StorageConnectionView view, StorageCapacityProbeService capacity, CancellationToken cancellationToken)
    {
        var measured = await capacity.GetTenantCapacityAsync(tenant.TenantId!, view.Id, cancellationToken);
        return new LocalDiskResponse(view.Id, view.Name, agentId,
            view.Configuration.GetValueOrDefault("volume") ?? "",
            measured?.TotalBytes, measured?.FreeBytes, measured?.Status ?? StorageCapacityStatus.CapacityUnavailable);
    }

    private static IResult Failure(StorageConnectionOutcome outcome, string? code) => outcome switch
    {
        StorageConnectionOutcome.NotFound => Results.NotFound(new { error = "local_disk_not_found" }),
        StorageConnectionOutcome.TenantNotFound => Results.NotFound(new { error = "tenant_not_found" }),
        StorageConnectionOutcome.NameTaken => Results.Conflict(new { error = "storage_connection_name_taken" }),
        StorageConnectionOutcome.LimitReached => Results.Conflict(new { error = "connection_limit_reached" }),
        StorageConnectionOutcome.InUse => Results.Conflict(new { error = "connection_in_use" }),
        StorageConnectionOutcome.ConcurrentUpdate => Results.Conflict(new { error = "concurrent_update" }),
        StorageConnectionOutcome.Rejected => Results.Conflict(new { error = code ?? "rejected" }),
        _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
    };
}
