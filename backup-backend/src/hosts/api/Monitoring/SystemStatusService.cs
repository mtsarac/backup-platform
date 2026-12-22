using BackupPlatform.Agents.Platform;
using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Monitoring;

public sealed record SystemStatusResponse(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<SystemStatusArea> Areas,
    SystemStatusAgentSection Agents,
    IReadOnlyList<SystemStatusCertificate> Certificates,
    long FailedRunsLast24Hours,
    IReadOnlyList<SystemStatusAlert> Alerts);

public sealed record SystemStatusCertificate(
    string Source,
    string State,
    string Subject,
    DateTimeOffset? ExpiresAt,
    int? DaysRemaining,
    int WarningDays,
    string? Detail);

public sealed record SystemStatusAlert(
    string Key, string Kind, string Subject, string Severity, string State,
    DateTimeOffset? FirstSeenAt, DateTimeOffset? LastNotifiedAt, int SuppressedCount);

public sealed record SystemStatusAgentSection(int Silent, int SilentThresholdMinutes);

public sealed record SystemStatusArea(
    Guid Id,
    string Name,
    bool Enabled,
    bool SharedVolume,
    string State,
    SystemStatusAreaCapacity Capacity);

public sealed record SystemStatusAreaCapacity(
    long? TotalBytes,
    long? UsedBytes,
    long? FreeBytes,
    long AllocatableBytes,
    long ReservedFreeBytes,
    bool Available,
    string? UnavailableReason);

public interface IPlatformStatusSnapshotSource
{
    Task<SystemStatusResponse> CollectAsync(CancellationToken cancellationToken);
}

public sealed class SystemStatusService(
    StorageAreaCatalog catalog,
    CentralStorageCapacityClient capacity,
    PlatformAgentQueryService agents,
    IPlatformAdministrationStore platform,
    IPlatformAlertStore alerts,
    MonitoringOptions monitoring,
    TimeProvider time,
    IPublicHttpsCertificateObserver publicHttps) : IPlatformStatusSnapshotSource
{
    public async Task<SystemStatusResponse> GetAsync(CancellationToken cancellationToken)
    {
        var document = await CollectAsync(cancellationToken);
        var conditions = await alerts.ListActiveConditionsAsync(cancellationToken);
        return document with
        {
            Alerts = conditions.Select(condition => new SystemStatusAlert(condition.Key, condition.Kind.ToString(), condition.SubjectName,
                condition.Severity.ToString(), condition.State.ToString(), condition.FirstSeenAt, condition.LastNotifiedAt,
                condition.SuppressedCount)).ToList()
        };
    }

    public async Task<SystemStatusResponse> CollectAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await catalog.EnsureLoadedAsync(cancellationToken);
        var areas = catalog.Areas;
        var probes = new Dictionary<string, (CentralAreaCapacity Capacity, bool SharedVolume)>(StringComparer.Ordinal);
        if (areas.Count > 0)
        {
            foreach (var volume in capacity.ProbeVolumes(areas.Select(CentralStorageAreas.CapacityRoot).ToList()))
            {
                foreach (var area in volume.Areas)
                {
                    probes[area.AreaId] = (area, volume.Shared);
                }
            }
        }
        var areaEntries = areas.Select(area =>
        {
            probes.TryGetValue(area.Id.ToString("D"), out var probe);
            var measured = probe.Capacity;
            return new SystemStatusArea(
                area.Id,
                area.Name,
                area.Enabled,
                probe.SharedVolume,
                measured?.Status ?? StorageCapacityStatus.CapacityUnavailable,
                measured is null
                    ? new SystemStatusAreaCapacity(null, null, null, 0, area.ReservedFreeBytes ?? 0, false, StorageAreaUnavailableReason.Unreadable)
                    : new SystemStatusAreaCapacity(measured.TotalBytes, measured.UsedBytes, measured.FreeBytes,
                        measured.AllocatableBytes, measured.ReservedFreeBytes, measured.Available, measured.UnavailableReason));
        }).ToList();
        var silentAgents = await agents.CountSilentAsync(monitoring.SilentAgentAfter, cancellationToken);
        var failedRuns = await platform.CountFailedRunsAsync(now, cancellationToken);
        var certificates = new List<SystemStatusCertificate>();
        if (monitoring.PublicHttps.EndpointUri is not null)
        {
            certificates.Add(await publicHttps.ObserveAsync(cancellationToken));
        }
        return new SystemStatusResponse(
            now, areaEntries, new SystemStatusAgentSection(silentAgents, monitoring.SilentAgentAfterMinutes), certificates, failedRuns, []);
    }
}
