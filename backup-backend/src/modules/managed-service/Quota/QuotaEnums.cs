namespace BackupPlatform.ManagedService.Quota;

public enum QuotaAccountingMode
{
    LogicalArtifactBytes = 1,
    PhysicalReplicaBytes = 2
}

public enum QuotaState
{
    Unlimited = 0,
    Normal = 1,
    Warning = 2,
    Critical = 3,
    OverQuota = 4
}
