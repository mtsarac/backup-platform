namespace BackupPlatform.Domain.Backups;

public enum BackupChainJoinOutcome
{
    Extended = 1,
    Replay,
    Gap,
    ForkMismatch,
    NoForwardProgress,
    FamilyMismatch
}

public sealed record BackupChainPosition
{
    public BackupChainPosition(Guid databaseFamilyId, Guid recoveryForkId, decimal coveredThroughLsn)
    {
        BackupGuard.Id(databaseFamilyId);
        BackupGuard.Id(recoveryForkId);
        if (coveredThroughLsn < 0 || decimal.Truncate(coveredThroughLsn) != coveredThroughLsn)
            throw new ArgumentException("An LSN is a nonnegative whole number.", nameof(coveredThroughLsn));
        DatabaseFamilyId = databaseFamilyId;
        RecoveryForkId = recoveryForkId;
        CoveredThroughLsn = coveredThroughLsn;
    }

    public Guid DatabaseFamilyId { get; }
    public Guid RecoveryForkId { get; }
    public decimal CoveredThroughLsn { get; }

    public BackupChainJoinOutcome Join(BackupChainMetadata log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (log.BackupType != BackupTypes.TransactionLog)
            throw new ArgumentException("Only a transaction log joins a chain.", nameof(log));
        if (log.DatabaseFamilyId != DatabaseFamilyId) return BackupChainJoinOutcome.FamilyMismatch;
        if (log.RecoveryForkId != RecoveryForkId) return BackupChainJoinOutcome.ForkMismatch;
        if (log.FirstLsn > CoveredThroughLsn) return BackupChainJoinOutcome.Gap;
        if (log.LastLsn <= CoveredThroughLsn) return BackupChainJoinOutcome.NoForwardProgress;
        return log.FirstLsn == CoveredThroughLsn ? BackupChainJoinOutcome.Extended : BackupChainJoinOutcome.Replay;
    }

    public bool IsResetFork(BackupChainMetadata log)
    {
        ArgumentNullException.ThrowIfNull(log);
        return log.RecoveryForkId != RecoveryForkId && log.ForkPointLsn is { } forkPoint && forkPoint > CoveredThroughLsn;
    }
}
