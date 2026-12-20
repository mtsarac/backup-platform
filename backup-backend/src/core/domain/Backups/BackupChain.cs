using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public enum BackupChainAdmissionState
{
    Active = 1,
    Closed,
    Broken
}

public static class BackupChainBrokenReasons
{
    public const string LogContinuity = "log-continuity";
    public const string DifferentialBase = "differential-base";
    public const string AnchorUnavailable = "anchor-unavailable";
    public const string ExternalBackup = "external-backup";
}
public sealed record BackupChainMetadata
{
    public BackupChainMetadata(string backupType, decimal firstLsn, decimal lastLsn, decimal? anchorBaseLsn, decimal? differentialBaseLsn,
        Guid? databaseFamilyId, Guid? recoveryForkId, decimal? forkPointLsn, DateTimeOffset backupFinishedAt, DateTimeOffset? lastValidRestoreTime,
        string recoveryModel, bool hasBulkLoggedData, bool isCopyOnly, string databaseName)
    {
        if (!BackupTypes.IsKnown(backupType)) throw new ArgumentException("Unknown backup type.", nameof(backupType));
        if (firstLsn < 0 || lastLsn < firstLsn) throw new ArgumentException("A backup's LSN range is invalid.", nameof(firstLsn));
        if (anchorBaseLsn < 0 || differentialBaseLsn < 0 || forkPointLsn < 0) throw new ArgumentException("An LSN cannot be negative.", nameof(anchorBaseLsn));
        if (databaseFamilyId == Guid.Empty) throw new ArgumentException("A database family identifier cannot be empty.", nameof(databaseFamilyId));
        if (recoveryForkId == Guid.Empty) throw new ArgumentException("A recovery fork identifier cannot be empty.", nameof(recoveryForkId));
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
        BackupFinishedAt = backupFinishedAt.ToUniversalTime();
        LastValidRestoreTime = lastValidRestoreTime?.ToUniversalTime();
        RecoveryModel = recoveryModel;
        HasBulkLoggedData = hasBulkLoggedData;
        IsCopyOnly = isCopyOnly;
        DatabaseName = databaseName;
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

    public void Break(string reason, DateTimeOffset at)
    {
        if (AdmissionState != BackupChainAdmissionState.Active) return;
        BackupGuard.Text(reason, 64);
        AdmissionState = BackupChainAdmissionState.Broken;
        BrokenReason = reason;
        ClosedAt = BackupGuard.Timestamp(at);
    }
}
