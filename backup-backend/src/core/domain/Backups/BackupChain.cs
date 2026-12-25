using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public enum BackupChainAdmissionState
{
    Active = 1,
    Closed,
    Broken
}

public sealed record BackupChainMetadata
{
    public BackupChainMetadata(string backupType, decimal firstLsn, decimal lastLsn, decimal? anchorBaseLsn, decimal? differentialBaseLsn,
        Guid? databaseFamilyId, Guid? recoveryForkId, decimal? forkPointLsn, DateTimeOffset backupFinishedAt, DateTimeOffset? lastValidRestoreTime,
        string recoveryModel, bool hasBulkLoggedData, bool isCopyOnly, string databaseName, int? sourceUtcOffsetMinutes = null)
    {
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        if (firstLsn < 0 || lastLsn < firstLsn) throw new ArgumentException("A backup's LSN range is invalid.", nameof(firstLsn));
        if (anchorBaseLsn < 0 || differentialBaseLsn < 0 || forkPointLsn < 0) throw new ArgumentException("An LSN cannot be negative.", nameof(anchorBaseLsn));
        if (databaseFamilyId == Guid.Empty) throw new ArgumentException("A database family identifier cannot be empty.", nameof(databaseFamilyId));
        if (recoveryForkId == Guid.Empty) throw new ArgumentException("A recovery fork identifier cannot be empty.", nameof(recoveryForkId));
        if (sourceUtcOffsetMinutes is < -840 or > 840) throw new ArgumentException("A UTC offset lies within fourteen hours.", nameof(sourceUtcOffsetMinutes));
        BackupGuard.Text(recoveryModel, 16);
        BackupGuard.Text(databaseName, 128);
        BackupType = backupType;
        FirstLsn = firstLsn;
        LastLsn = lastLsn;
        AnchorBaseLsn = anchorBaseLsn;
        DifferentialBaseLsn = differentialBaseLsn;
        DatabaseFamilyId = databaseFamilyId;
        RecoveryForkId = recoveryForkId;
        ForkPointLsn = forkPointLsn;
        var finishedRaw = backupFinishedAt.ToUniversalTime();
        if (backupType == BackupTypes.TransactionLog && !hasBulkLoggedData)
        {
            BackupFinishedAt = finishedRaw;
            LastValidRestoreTime = lastValidRestoreTime?.ToUniversalTime();
        }
        else
        {
            var remainder = finishedRaw.UtcTicks % TimeSpan.TicksPerSecond;
            BackupFinishedAt = remainder == 0 ? finishedRaw : new(finishedRaw.UtcTicks + TimeSpan.TicksPerSecond - remainder, TimeSpan.Zero);
            if (lastValidRestoreTime is { } valid)
            {
                var utc = valid.ToUniversalTime();
                var validRemainder = utc.UtcTicks % TimeSpan.TicksPerSecond;
                var ceiling = validRemainder == 0 ? utc : new(utc.UtcTicks + TimeSpan.TicksPerSecond - validRemainder, TimeSpan.Zero);
                LastValidRestoreTime = backupType == BackupTypes.TransactionLog ? ceiling : ceiling >= BackupFinishedAt ? ceiling : BackupFinishedAt;
            }
        }
        RecoveryModel = recoveryModel;
        HasBulkLoggedData = hasBulkLoggedData;
        IsCopyOnly = isCopyOnly;
        DatabaseName = databaseName;
        SourceUtcOffsetMinutes = sourceUtcOffsetMinutes;
    }

    public string BackupType { get; }
    public decimal FirstLsn { get; }
    public decimal LastLsn { get; }
    public decimal? AnchorBaseLsn { get; }
    public decimal? DifferentialBaseLsn { get; }
    public Guid? DatabaseFamilyId { get; }
    public Guid? RecoveryForkId { get; }
    public decimal? ForkPointLsn { get; }
    public DateTimeOffset BackupFinishedAt { get; }
    public DateTimeOffset? LastValidRestoreTime { get; }
    public string RecoveryModel { get; }
    public bool HasBulkLoggedData { get; }
    public bool IsCopyOnly { get; }
    public string DatabaseName { get; }
    public int? SourceUtcOffsetMinutes { get; }
}

public sealed class BackupChain : ITenantOwned
{
    private BackupChain() { TenantId = null!; AgentId = null!; DatabaseName = null!; }
    public BackupChain(Guid id, TenantId tenantId, Guid jobId, AgentId agentId, string databaseName, Guid databaseFamilyId,
        Guid anchorArtifactId, DateTimeOffset createdAt)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(jobId);
        BackupGuard.Id(anchorArtifactId);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(agentId);
        if (databaseFamilyId == Guid.Empty) throw new ArgumentException("A database family identifier cannot be empty.", nameof(databaseFamilyId));
        BackupGuard.Text(databaseName, 128);
        var created = BackupGuard.Timestamp(createdAt);
        Id = id;
        TenantId = tenantId;
        JobId = jobId;
        AgentId = agentId;
        DatabaseName = databaseName;
        DatabaseFamilyId = databaseFamilyId;
        AnchorArtifactId = anchorArtifactId;
        AdmissionState = BackupChainAdmissionState.Active;
        CreatedAt = created;
        LastMemberAt = created;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid JobId { get; private set; }
    public AgentId AgentId { get; private set; }
    public string DatabaseName { get; private set; }
    public Guid DatabaseFamilyId { get; private set; }
    public Guid AnchorArtifactId { get; private set; }
    public BackupChainAdmissionState AdmissionState { get; private set; }
    public string? BrokenReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public DateTimeOffset LastMemberAt { get; private set; }

    public void RecordMember(DateTimeOffset at)
    {
        if (AdmissionState != BackupChainAdmissionState.Active) throw new InvalidOperationException("Only an active chain accepts members.");
        var moment = BackupGuard.Timestamp(at);
        if (moment > LastMemberAt) LastMemberAt = moment;
    }

    public void Close(DateTimeOffset at)
    {
        if (AdmissionState != BackupChainAdmissionState.Active) return;
        AdmissionState = BackupChainAdmissionState.Closed;
        ClosedAt = BackupGuard.Timestamp(at);
    }

    public void Break(BackupChainBreakReason reason, DateTimeOffset at)
    {
        if (AdmissionState != BackupChainAdmissionState.Active) return;
        AdmissionState = BackupChainAdmissionState.Broken;
        BrokenReason = BackupChainBreakReasonText.Of(reason);
        ClosedAt = BackupGuard.Timestamp(at);
    }

    public BackupChainAdmissionResult AdmitLog(BackupChainMetadata log, BackupChainPosition path)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(path);
        if (AdmissionState != BackupChainAdmissionState.Active) return BackupChainAdmissionResult.Skipped();
        return path.Join(log) switch
        {
            BackupChainJoinOutcome.Extended => Admit(log),
            BackupChainJoinOutcome.Replay => Replay(log),
            BackupChainJoinOutcome.Gap => BreakFor(BackupChainBreakReason.LogCoverage, log.BackupFinishedAt),
            BackupChainJoinOutcome.ForkMismatch => BreakFor(path.IsResetFork(log) ? BackupChainBreakReason.ResetFork : BackupChainBreakReason.LogFork, log.BackupFinishedAt),
            _ => BackupChainAdmissionResult.Skipped()
        };
    }

    public BackupChainAdmissionResult AdmitDifferential(BackupChainMetadata differential, BackupChainMetadata? anchor)
    {
        ArgumentNullException.ThrowIfNull(differential);
        if (AdmissionState != BackupChainAdmissionState.Active) return BackupChainAdmissionResult.Skipped();
        if (anchor is null || anchor.IsCopyOnly || differential.DatabaseFamilyId != DatabaseFamilyId || anchor.DatabaseFamilyId != DatabaseFamilyId
            || differential.DifferentialBaseLsn is null
            || differential.DifferentialBaseLsn != anchor.FirstLsn)
            return BreakFor(BackupChainBreakReason.DifferentialBase, differential.BackupFinishedAt);
        return Admit(differential);
    }

    public BackupChainAdmissionResult ObserveRecoveryModel(string recoveryModel)
    {
        if (string.Equals(recoveryModel, BackupRecoveryModels.Simple, StringComparison.OrdinalIgnoreCase))
            return BackupChainAdmissionResult.Recorded(BackupChainAdmissionEvent.SimpleRecoveryModel);
        if (string.Equals(recoveryModel, BackupRecoveryModels.Full, StringComparison.OrdinalIgnoreCase)
            || string.Equals(recoveryModel, BackupRecoveryModels.BulkLogged, StringComparison.OrdinalIgnoreCase))
            return BackupChainAdmissionResult.Recorded(BackupChainAdmissionEvent.FullRecoveryModel);
        return BackupChainAdmissionResult.Skipped();
    }

    public BackupChainAdmissionResult ObserveRequiredMemberUnavailable(DateTimeOffset at) =>
        BreakFor(BackupChainBreakReason.RequiredMember, at);

    public BackupChainAdmissionResult ObserveExternalFull(DateTimeOffset at) =>
        BreakFor(BackupChainBreakReason.ExternalFull, at);

    public BackupChainAdmissionResult ObserveExternalLog(DateTimeOffset at) =>
        BreakFor(BackupChainBreakReason.ExternalLog, at);

    private BackupChainAdmissionResult Admit(BackupChainMetadata member)
    {
        RecordMember(member.BackupFinishedAt);
        return BackupChainAdmissionResult.Accepted();
    }

    private BackupChainAdmissionResult Replay(BackupChainMetadata member)
    {
        RecordMember(member.BackupFinishedAt);
        return BackupChainAdmissionResult.Replay();
    }

    private BackupChainAdmissionResult BreakFor(BackupChainBreakReason reason, DateTimeOffset at)
    {
        Break(reason, at);
        return BackupChainAdmissionResult.Broken(reason);
    }
}
