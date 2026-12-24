using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Restores;

public sealed class RestorePart : ITenantOwned
{
    private RestorePart() { TenantId = null!; BackupType = null!; }

    internal RestorePart(Guid id, TenantId tenantId, Guid operationId, int ordinal, Guid artifactId, Guid replicaId, string backupType, DateTimeOffset createdAt,
        decimal? firstLsn = null, decimal? lastLsn = null)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(operationId);
        BackupGuard.Id(artifactId);
        BackupGuard.Id(replicaId);
        ArgumentNullException.ThrowIfNull(tenantId);
        if (ordinal < 1) throw new ArgumentException("A restore part ordinal starts at one.");
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.");
        if (firstLsn is { } first && lastLsn is { } last)
        {
            if (first < 0 || last < first) throw new ArgumentException("Invalid LSN range.");
        }
        else if (firstLsn is not null || lastLsn is not null) throw new ArgumentException("An LSN range has both ends.");
        Id = id;
        TenantId = tenantId;
        OperationId = operationId;
        Ordinal = ordinal;
        ArtifactId = artifactId;
        ReplicaId = replicaId;
        BackupType = backupType;
        FirstLsn = firstLsn;
        LastLsn = lastLsn;
        CreatedAt = BackupGuard.Timestamp(createdAt);
        Outcome = RestorePartOutcome.Pending;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid OperationId { get; private set; }
    public int Ordinal { get; private set; }
    public Guid ArtifactId { get; private set; }
    public Guid ReplicaId { get; private set; }
    public string BackupType { get; private set; }
    public decimal? FirstLsn { get; private set; }
    public decimal? LastLsn { get; private set; }
    public RestorePartOutcome Outcome { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }

    public bool IsTerminal => Outcome != RestorePartOutcome.Pending;

    internal void SwitchReplica(Guid replicaId)
    {
        BackupGuard.Id(replicaId);
        if (IsTerminal) throw new InvalidOperationException("A finished restore part cannot change its replica.");
        ReplicaId = replicaId;
    }

    internal void Finish(RestorePartOutcome outcome, DateTimeOffset now)
    {
        if (outcome == RestorePartOutcome.Pending) throw new ArgumentException("A finished restore part needs a terminal outcome.");
        if (IsTerminal) throw new InvalidOperationException("Terminal outcome is immutable.");
        Outcome = outcome;
        CompletedAt = BackupGuard.Timestamp(now);
    }
}

public sealed record RestorePartReport(int Ordinal, RestorePartOutcome Outcome)
{
    public bool IsTerminal => Outcome != RestorePartOutcome.Pending;
}
