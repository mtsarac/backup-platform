using System.Text;

namespace BackupPlatform.Contracts.Agents;

public static class AgentProtocolHeader
{
    public const string Name = "X-Backup-Agent-Protocol";
}

public static class AgentErrorCodes
{
    public const string ProtocolIncompatible = "protocol_incompatible";
    public const string ProtocolMissing = "protocol_missing";
    public const string RateLimited = "rate_limited";
    public const string InvalidRequest = "invalid_request";
}

public static class AgentErrorActions
{
    public const string UpgradeAgent = "upgrade_agent";
    public const string WaitForServerUpgrade = "wait_for_server_upgrade";
    public const string RetryLater = "retry_later";
}

public sealed record AgentRuntimeInfo
{
    public string? OsDescription { get; init; }
    public string? RuntimeVersion { get; init; }
}

public sealed record AgentHeartbeatRequest
{
    public string AgentVersion { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string? CapabilityRevision { get; init; }
    public AgentRuntimeInfo? Runtime { get; init; }
}

public sealed record AgentHeartbeatResponse
{
    public DateTimeOffset ServerTime { get; init; }
    public int HeartbeatIntervalSeconds { get; init; }
    public int OfflineTimeoutSeconds { get; init; }
    public AgentServerProtocol Protocol { get; init; } = new();
    public bool CapabilitySyncRequested { get; init; }
    public string? DiscoveryScanReason { get; init; }
}

public sealed record AgentTaskEnvelope
{
    public string Id { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public BackupPlatform.Contracts.Backups.BackupTaskSnapshot? Backup { get; init; }
    public BackupPlatform.Contracts.Backups.DeleteReplicaTaskSnapshot? DeleteReplica { get; init; }
    public BackupPlatform.Contracts.Backups.ReplicaRepairTaskSnapshot? ReplicaRepair { get; init; }
    public BackupPlatform.Contracts.Restores.RestoreTaskSnapshot? Restore { get; init; }
    public BackupPlatform.Contracts.Downloads.DownloadTaskSnapshot? Download { get; init; }
    public BackupPlatform.Contracts.Restores.RestoreCleanupSnapshot? RestoreCleanup { get; init; }
    public BackupPlatform.Contracts.Storage.CapacityProbeTaskRequest? CapacityProbe { get; init; }
    public BackupPlatform.Contracts.Files.FileBrowseTaskRequest? FileBrowse { get; init; }
}

public sealed record AgentPollResponse
{
    public string Cursor { get; init; } = string.Empty;
    public IReadOnlyList<AgentTaskEnvelope> Tasks { get; init; } = [];
    public int NextPollAfterSeconds { get; init; }
}

public static class AgentPushChannelContract
{
    public const string HubPath = "/hubs/agent";
    public const string ServerHelloMethod = "ServerHello";
    public const string ProtocolNoticeMethod = "ProtocolNotice";
    public const string PollHintMethod = "PollHint";

    public const string NoticeUpgradeRequired = "upgrade_required";
    public const string NoticeServerUpgradeRequired = "server_upgrade_required";
    public const string NoticeUpgradeAvailable = "upgrade_available";
}

public sealed record AgentServerHello
{
    public Guid AgentId { get; init; }
    public DateTimeOffset ServerTime { get; init; }
    public AgentServerProtocol Protocol { get; init; } = new();
    public int HeartbeatIntervalSeconds { get; init; }
}

public sealed record AgentProtocolNotice
{
    public string Kind { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public AgentServerProtocol Protocol { get; init; } = new();
}

public sealed record AgentPollHint
{
    public string Reason { get; init; } = string.Empty;
}
