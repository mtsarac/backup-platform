using BackupPlatform.Api.Security;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;

namespace BackupPlatform.Api.Endpoints;

public sealed record LocalDiskResponse(
    Guid Id, string Name, Guid AgentId, string Path, long? TotalBytes, long? FreeBytes, string CapacityStatus);

public static class LocalDiskEndpoints
{
    public static IEndpointRouteBuilder MapLocalDiskEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenant = endpoints.MapTenantGroup();
        tenant.MapGet("/agents/{agentId:guid}/local-disks", ListAsync)
            .RequireAuthorization(AuthorizationPolicies.TenantAccess)
            .Produces<LocalDiskResponse[]>();
        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        Guid agentId, ITenantContext tenant, IStorageConnectionStore store, StorageCapacityProbeService capacity,
        CancellationToken cancellationToken)
    {
        var records = await store.ListAsync(tenant.TenantId!, cancellationToken);
        if (records is null) return Results.NotFound();
        var disks = new List<LocalDiskResponse>();
        foreach (var record in records.Where(record => record.Connection.ProviderType == StorageProviderTypes.Local
            && Guid.TryParse(record.Connection.Configuration.GetValueOrDefault("agentId"), out var owner) && owner == agentId))
        {
            var measured = await capacity.GetTenantCapacityAsync(tenant.TenantId!, record.Connection.Id, cancellationToken);
            disks.Add(new LocalDiskResponse(record.Connection.Id, record.Connection.Name, agentId,
                record.Connection.Configuration.GetValueOrDefault("volume") ?? "",
                measured?.TotalBytes, measured?.FreeBytes, measured?.Status ?? StorageCapacityStatus.CapacityUnavailable));
        }
        return Results.Ok(disks);
    }
}
