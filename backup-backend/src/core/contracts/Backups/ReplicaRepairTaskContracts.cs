namespace BackupPlatform.Contracts.Backups;

public static class ReplicaLifecycleProtocol
{
    public const string Capability = "replica.agent-lifecycle";
    public const string RepairTaskType = "replica-repair";
}

public sealed record ReplicaRepairSourceContract
{
    public Guid ReplicaId { get; init; }
    public string StorageProvider { get; init; } = string.Empty;
    public string StorageTarget { get; init; } = string.Empty;
    public Guid StorageConnectionId { get; init; }
    public string StorageKey { get; init; } = string.Empty;
}

public sealed record ReplicaRepairTargetContract
{
    public string StorageProvider { get; init; } = string.Empty;
    public Guid StorageConnectionId { get; init; }
    public string StorageTarget { get; init; } = string.Empty;
}

public sealed record ReplicaRepairTaskSnapshot
{
    public int Version { get; init; } = 1;
    public Guid OperationId { get; init; }
    public Guid TenantId { get; init; }
    public Guid AgentId { get; init; }
    public Guid ArtifactId { get; init; }
    public Guid LeaseToken { get; init; }
    public DateTimeOffset LeaseExpiresAt { get; init; }
    public long SizeBytes { get; init; }
    public string Checksum { get; init; } = string.Empty;
    public ReplicaRepairTargetContract Target { get; init; } = new();
    public IReadOnlyList<ReplicaRepairSourceContract> Sources { get; init; } = [];
}

public sealed record ReplicaRepairLeaseRequest
{
    public Guid LeaseToken { get; init; }
}

public sealed record ReplicaRepairLeaseResponse
{
    public DateTimeOffset LeaseExpiresAt { get; init; }
    public bool CancellationRequested { get; init; }
}

public sealed record ReplicaRepairPinRequest
{
    public Guid LeaseToken { get; init; }
    public Guid SourceReplicaId { get; init; }
    public string TargetKey { get; init; } = string.Empty;
}

public sealed record ReplicaRepairProgressRequest
{
    public Guid LeaseToken { get; init; }
    public long TransferredBytes { get; init; }
}

public sealed record ReplicaRepairCleanupRequest
{
    public Guid LeaseToken { get; init; }
    public string TargetKey { get; init; } = string.Empty;
}

public sealed record ReplicaRepairCleanupResponse
{
    public bool Allowed { get; init; }
}

public static class ReplicaRepairOutcomes
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public const string TargetConflict = "target_conflict";
}

public sealed record ReplicaRepairCompletionRequest
{
    public Guid LeaseToken { get; init; }
    public string Outcome { get; init; } = string.Empty;
    public string? FailureCode { get; init; }
    public string? Reason { get; init; }
    public string? VerificationMethod { get; init; }
    public TaskStorageCatalogRecord? DriveRecord { get; init; }
    public string? OrphanKey { get; init; }
    public bool OrphanQuarantine { get; init; }
}
