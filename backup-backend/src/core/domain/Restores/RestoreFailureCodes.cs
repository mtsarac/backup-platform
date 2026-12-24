namespace BackupPlatform.Domain.Restores;

public static class RestoreFailureCodes
{
    public const string Cancelled = "Cancelled";
    public const string AgentLost = "AgentLost";
    public const string NotClaimed = "NotClaimed";

    public static bool IsPlatformOnly(string? code) => code is Cancelled or AgentLost or NotClaimed;
}

public enum RestoreSourceRejection
{
    ReplicaNotFound = 1,
    ReplicaNotRestorable,
    ReplicaNotVerified,
    ChecksumUnavailable,
    BackupTypeUnsupported,
    AgentTransferRequired,
    NoAccessibleReplica,
    SourceTimeZoneUnknown
}
