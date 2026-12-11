using BackupPlatform.Domain.Backups;

namespace BackupPlatform.ManagedService.Quota;

public readonly record struct ReplicaFact(
    Guid ArtifactId, long ArtifactSizeBytes, long ReplicaSizeBytes, ReplicaStorageFacts Storage, BackupReplicaStatus Status, bool Verified = true)
{
    public bool IsSoftDeleted => Status == BackupReplicaStatus.DeletePending && Verified;
}

public sealed class QuotaUsageAccumulator(QuotaAccountingMode mode, QuotaScopeRule scope)
{
    private readonly HashSet<Guid> _countedArtifacts = [];

    public long TotalBytes { get; private set; }

    public void Add(ReplicaFact replica)
    {
        if (!BackupReplicaStorage.Occupies(replica.Status) || replica.IsSoftDeleted || !scope.Matches(replica.Storage))
        {
            return;
        }
        switch (mode)
        {
            case QuotaAccountingMode.LogicalArtifactBytes:
                if (_countedArtifacts.Add(replica.ArtifactId))
                {
                    TotalBytes = Saturating(TotalBytes, replica.ArtifactSizeBytes);
                }
                break;
            case QuotaAccountingMode.PhysicalReplicaBytes:
                TotalBytes = Saturating(TotalBytes, replica.ReplicaSizeBytes);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static long Saturating(long total, long bytes) => bytes <= 0 ? total : total > long.MaxValue - bytes ? long.MaxValue : total + bytes;
}

public static class QuotaAccounting
{
    public static QuotaUsageAccumulator NewAccumulator(QuotaPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new QuotaUsageAccumulator(policy.AccountingMode, policy.IncludedStorageScopes);
    }

    public static long Contribution(QuotaPolicy policy, IEnumerable<ReplicaFact> replicasOfOneArtifact)
    {
        var accumulator = NewAccumulator(policy);
        foreach (var replica in replicasOfOneArtifact)
        {
            accumulator.Add(replica);
        }
        return accumulator.TotalBytes;
    }
}
