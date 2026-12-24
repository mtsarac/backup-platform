namespace BackupPlatform.Contracts.Discovery;

public static class DiscoveryProtocol
{
    public const string Capability = "discovery.database-inventory";

    public const int MaximumInstancesPerReport = 64;
    public const int MaximumDatabasesPerInstance = 5000;
    public const int MaximumDatabasesPerReport = 20_000;
    public const int MaximumReportBytes = 4 * 1024 * 1024;
}

public static class DiscoveryScanReasons
{
    public const string Initial = "initial";
    public const string Periodic = "periodic";
    public const string Manual = "manual";
}

public static class DiscoveryEngines
{
    public const string MsSql = "mssql";
    public const string PostgreSql = "postgres";
}

public static class DiscoverySources
{
    public const string Service = "Service";
    public const string Listener = "Listener";
    public const string Docker = "Docker";
}

public static class DiscoverySourceStates
{
    public const string Scanned = "Scanned";
    public const string Unavailable = "Unavailable";
    public const string Disabled = "Disabled";
    public const string Failed = "Failed";
}

public static class DiscoveryReachability
{
    public const string Reachable = "Reachable";
    public const string Unreachable = "Unreachable";
    public const string Unknown = "Unknown";
}

public static class DiscoveryAccess
{
    public const string CredentialsRequired = "CredentialsRequired";
    public const string Authenticated = "Authenticated";
    public const string AuthenticationFailed = "AuthenticationFailed";
    public const string Unreachable = "Unreachable";
    public const string Error = "Error";
    public const string Unknown = "Unknown";
}

public static class DiscoveryOutcomes
{
    public const string Completed = "Completed";
    public const string Partial = "Partial";
    public const string Failed = "Failed";
}

public static class DiscoverySupportNames
{
    public const string Supported = "Supported";
    public const string Unsupported = "Unsupported";
    public const string Unknown = "Unknown";
}

public static class DiscoveryDatabaseStates
{
    public const string Online = "Online";
    public const string Offline = "Offline";
    public const string Unknown = "Unknown";
}

public sealed record AgentDiscoveryPlan
{
    public Guid ScanId { get; init; }
    public string Reason { get; init; } = DiscoveryScanReasons.Periodic;
    public bool IncludeDocker { get; init; } = true;
    public int TimeoutSeconds { get; init; } = 120;
    public string? OnlyInstanceKey { get; init; }
    public IReadOnlyList<AgentDiscoveryBinding> Bindings { get; init; } = [];
}

public sealed record AgentDiscoveryBinding
{
    public string InstanceKey { get; init; } = string.Empty;
    public string Engine { get; init; } = DiscoveryEngines.MsSql;
    public string? CredentialReference { get; init; }
    public bool IntegratedSecurity { get; init; }
    public bool Encrypt { get; init; } = true;
    public bool TrustServerCertificate { get; init; }
}

public sealed record AgentDiscoveryReport
{
    public string Outcome { get; init; } = DiscoveryOutcomes.Completed;
    public string? FailureCode { get; init; }
    public IReadOnlyList<AgentDiscoverySourceStatus> Sources { get; init; } = [];
    public IReadOnlyList<AgentDiscoveredInstance> Instances { get; init; } = [];
}

public sealed record AgentDiscoverySourceStatus
{
    public string Source { get; init; } = string.Empty;
    public string Status { get; init; } = DiscoverySourceStates.Scanned;
    public string? ReasonCode { get; init; }
}

public sealed record AgentDiscoveredInstance
{
    public string InstanceKey { get; init; } = string.Empty;
    public string Engine { get; init; } = DiscoveryEngines.MsSql;
    public string Source { get; init; } = DiscoverySources.Service;
    public string DisplayName { get; init; } = string.Empty;
    public string? InstanceName { get; init; }
    public string Host { get; init; } = "localhost";
    public int? Port { get; init; }
    public string? Version { get; init; }
    public string? Edition { get; init; }
    public string? HostPlatform { get; init; }
    public string? ContainerName { get; init; }
    public string? ContainerImage { get; init; }
    public string Reachability { get; init; } = DiscoveryReachability.Unknown;
    public string Access { get; init; } = DiscoveryAccess.Unknown;
    public string? AccessReasonCode { get; init; }
    public string FullBackup { get; init; } = DiscoverySupportNames.Unknown;
    public string? FullBackupReasonCode { get; init; }
    public IReadOnlyList<AgentDiscoveredDatabase>? Databases { get; init; }
}

public sealed record AgentDiscoveredDatabase
{
    public string Name { get; init; } = string.Empty;
    public bool IsSystem { get; init; }
    public string State { get; init; } = DiscoveryDatabaseStates.Unknown;
    public string FullBackup { get; init; } = DiscoverySupportNames.Unknown;
    public string? FullBackupReasonCode { get; init; }
    public string? RecoveryModel { get; init; }
}

public static class DiscoveryRecoveryModels
{
    public const string Simple = "Simple";
    public const string Full = "Full";
    public const string BulkLogged = "BulkLogged";
    public const string Unknown = "Unknown";
}
