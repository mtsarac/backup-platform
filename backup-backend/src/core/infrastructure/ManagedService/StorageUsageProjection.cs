using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace BackupPlatform.Infrastructure.ManagedService;

internal sealed class StorageUsageProjection
{
    private readonly SortedDictionary<Guid, TenantChange> _tenants = [];

    private StorageUsageProjection()
    {
    }

    public static StorageUsageProjection? Capture(PlatformDbContext context)
    {
        context.ChangeTracker.DetectChanges();
        StorageUsageProjection? projection = null;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            switch (entry.Entity)
            {
                case BackupReplica replica when entry.State is EntityState.Added or EntityState.Deleted
                    || (entry.State == EntityState.Modified && entry.Property(nameof(BackupReplica.Status)).IsModified
                        && !Equals(entry.Property(nameof(BackupReplica.Status)).OriginalValue, replica.Status)):
                {
                    projection ??= new StorageUsageProjection();
                    StoredReplica? original = entry.State == EntityState.Added
                        ? null
                        : new StoredReplica(replica.Id, replica.SizeBytes, replica.StorageConnectionId, (BackupReplicaStatus)entry.Property(nameof(BackupReplica.Status)).OriginalValue!,
                            (string)entry.Property(nameof(BackupReplica.VerificationState)).OriginalValue! == "Verified");
                    projection.Tenant(replica.TenantId).Artifact(replica.ArtifactId).Reverts[replica.Id] = original;
                    break;
                }
                case BackupArtifact artifact when entry.State == EntityState.Deleted:
                    projection ??= new StorageUsageProjection();
                    projection.Tenant(artifact.TenantId).Artifact(artifact.Id).DeletedSize = artifact.SizeBytes;
                    break;
                case ReplicaRepairOperation repair when RepairHoldChanged(entry, repair):
                    projection ??= new StorageUsageProjection();
                    projection.Tenant(repair.TenantId).RepairHoldChanged = true;
                    break;
                case BackupRun run when entry.State == EntityState.Modified && run.IsTerminal
                    && entry.Property(nameof(BackupRun.Status)).OriginalValue is BackupStatus original && !BackupRun.IsTerminalStatus(original):
                    projection ??= new StorageUsageProjection();
                    projection.Tenant(run.TenantId).EndedRuns.Add(run.Id);
                    break;
            }
        }
        return projection;
    }

    public async Task ApplyAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (_, change) in _tenants)
        {
            if (!await TenantUsageEngine.LockTenantAsync(context, change.TenantId, cancellationToken))
            {
                continue;
            }
            var released = 0;
            foreach (var runId in change.EndedRuns)
            {
                released += await TenantUsageEngine.ReleaseReservationAsync(context, change.TenantId, runId, QuotaReservation.ReasonRunFinished, now, cancellationToken);
            }
            var policy = await TenantUsageEngine.ResolvePolicyAsync(context, change.TenantId, cancellationToken);
            var row = await TenantUsageEngine.ReadAsync(context, change.TenantId, cancellationToken);
            if (row is null || !row.IsComputedUnder(policy))
            {
                await TenantUsageEngine.EnsureCurrentAsync(context, change.TenantId, policy, now, cancellationToken);
                continue;
            }
            var delta = 0L;
            foreach (var (artifactId, artifact) in change.Artifacts)
            {
                delta += await DeltaAsync(context, change.TenantId, policy, artifactId, artifact, cancellationToken);
            }
            if (delta != 0)
            {
                await TenantUsageEngine.AdjustUsedAsync(context, change.TenantId, delta, cancellationToken);
            }
            if (released > 0 || delta != 0 || change.RepairHoldChanged)
            {
                await TenantUsageEngine.RefreshReservedAsync(context, change.TenantId, cancellationToken);
            }
        }
    }

    private static async Task<long> DeltaAsync(
        PlatformDbContext context, TenantId tenantId, QuotaPolicy policy, Guid artifactId, ArtifactChange artifact, CancellationToken cancellationToken)
    {
        var saved = await TenantUsageEngine.ReadArtifactAsync(context, tenantId, artifactId, cancellationToken);
        if (saved is null)
        {
            if (artifact.DeletedSize is not { } size) return 0;
            saved = new StoredArtifact(artifactId, size, [], await TenantUsageEngine.LoadConnectionFactsAsync(context, tenantId, cancellationToken));
        }
        var reverted = saved.Replicas.ToDictionary(replica => replica.Id);
        foreach (var (replicaId, original) in artifact.Reverts)
        {
            if (original is null)
            {
                reverted.Remove(replicaId);
            }
            else
            {
                reverted[replicaId] = original;
            }
        }
        return QuotaAccounting.Contribution(policy, saved.Replicas.Select(saved.ToFact))
            - QuotaAccounting.Contribution(policy, reverted.Values.Select(saved.ToFact));
    }

    private static bool RepairHoldChanged(EntityEntry entry, ReplicaRepairOperation repair)
    {
        if (entry.State == EntityState.Added) return repair.ReservedQuotaBytes > 0;
        var reserved = entry.Property(nameof(ReplicaRepairOperation.ReservedQuotaBytes));
        return entry.State == EntityState.Modified
            && (reserved.IsModified || entry.Property(nameof(ReplicaRepairOperation.Status)).IsModified)
            && (repair.ReservedQuotaBytes > 0 || (long)reserved.OriginalValue! > 0);
    }

    private TenantChange Tenant(TenantId tenantId)
    {
        if (!_tenants.TryGetValue(tenantId.Value, out var change))
        {
            _tenants[tenantId.Value] = change = new TenantChange(tenantId);
        }
        return change;
    }

    private sealed class TenantChange(TenantId tenantId)
    {
        public TenantId TenantId { get; } = tenantId;
        public SortedDictionary<Guid, ArtifactChange> Artifacts { get; } = [];
        public HashSet<Guid> EndedRuns { get; } = [];
        public bool RepairHoldChanged { get; set; }

        public ArtifactChange Artifact(Guid artifactId)
        {
            if (!Artifacts.TryGetValue(artifactId, out var artifact))
            {
                Artifacts[artifactId] = artifact = new ArtifactChange();
            }
            return artifact;
        }
    }

    private sealed class ArtifactChange
    {
        public Dictionary<Guid, StoredReplica?> Reverts { get; } = [];
        public long? DeletedSize { get; set; }
    }
}
