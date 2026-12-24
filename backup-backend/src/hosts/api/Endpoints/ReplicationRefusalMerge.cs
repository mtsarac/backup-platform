using BackupPlatform.Application.Backups;

namespace BackupPlatform.Api.Endpoints;

internal static class ReplicationRefusalMerge
{
    public static BackupReplicationView? WithRefusals(BackupReplicationView? view, Guid artifactId,
        IReadOnlyDictionary<(Guid ArtifactId, Guid StorageConnectionId, string StorageProvider), ReplicaRepairRefusalView> refusals)
    {
        if (view is null) return null;
        return view with
        {
            Destinations = [.. view.Destinations.Select(destination =>
                refusals.TryGetValue((artifactId, destination.StorageConnectionId ?? Guid.Empty, destination.StorageProvider), out var refusal)
                    ? destination with { RefusalCode = refusal.Code, RefusalAt = refusal.RefusedAt }
                    : destination)]
        };
    }

    public static BackupArtifactView WithRefusals(BackupArtifactView artifact,
        IReadOnlyDictionary<(Guid ArtifactId, Guid StorageConnectionId, string StorageProvider), ReplicaRepairRefusalView> refusals) =>
        artifact with { Replication = WithRefusals(artifact.Replication, artifact.Id, refusals) };

    public static BackupRunView WithRefusals(BackupRunView run,
        IReadOnlyDictionary<(Guid ArtifactId, Guid StorageConnectionId, string StorageProvider), ReplicaRepairRefusalView> refusals)
    {
        var attempts = run.Attempts.Select(attempt => attempt with
        {
            Replication = WithRefusals(attempt.Replication, attempt.Artifacts.FirstOrDefault()?.Id ?? Guid.Empty, refusals),
            Artifacts = [.. attempt.Artifacts.Select(artifact => WithRefusals(artifact, refusals))]
        }).ToArray();
        var selected = run.Attempts
            .OrderByDescending(attempt => attempt.Status == BackupRunViewStatus.Succeeded)
            .ThenByDescending(attempt => attempt.Number)
            .FirstOrDefault(attempt => attempt.Replication is not null);
        return run with
        {
            Attempts = attempts,
            Replication = WithRefusals(run.Replication, selected?.Artifacts.FirstOrDefault()?.Id ?? Guid.Empty, refusals)
        };
    }

    public static IReadOnlyDictionary<(Guid ArtifactId, Guid StorageConnectionId, string StorageProvider), ReplicaRepairRefusalView> ByDestination(
        IEnumerable<ReplicaRepairRefusalView> refusals) =>
        refusals.ToDictionary(r => (r.ArtifactId, r.StorageConnectionId, r.StorageProvider));
}
