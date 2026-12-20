using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Storage;

public sealed class WorkspacePlacementService(IStorageAreaCatalog catalog, CentralStorageCapacityClient capacity) : IWorkspacePlacement
{
    public Task<WorkspacePlacementResult> PlaceAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var areas = catalog.Areas;
        if (areas.Count == 0) return Task.FromResult(new WorkspacePlacementResult(WorkspacePlacementOutcome.NoArea));
        var enabled = areas.Where(area => area.Enabled).ToList();
        if (enabled.Count == 0) return Task.FromResult(new WorkspacePlacementResult(WorkspacePlacementOutcome.AreaDisabled));
        var capacities = capacity.ProbeVolumes(enabled.Select(CentralStorageAreas.CapacityRoot).ToList())
            .SelectMany(volume => volume.Areas)
            .ToDictionary(area => area.AreaId, StringComparer.Ordinal);
        var chosen = enabled
            .Select(area => (Area: area, Capacity: capacities.GetValueOrDefault(area.Id.ToString("D"))))
            .Where(candidate => candidate.Capacity is { Available: true } measured && measured.AllocatableBytes > 0)
            .OrderByDescending(candidate => candidate.Capacity?.AllocatableBytes ?? 0)
            .ThenBy(candidate => candidate.Area.Name, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Area.Id)
            .Select(candidate => candidate.Area)
            .FirstOrDefault();
        return Task.FromResult(chosen is null
            ? new WorkspacePlacementResult(WorkspacePlacementOutcome.NoArea)
            : new WorkspacePlacementResult(WorkspacePlacementOutcome.Placed, chosen.Id));
    }
}
