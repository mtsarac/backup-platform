using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.PostgreSql.Tools;

namespace BackupPlatform.Agent.Host;

public sealed class AgentBackupOptions
{
    public const string SectionName = "Backup";

    public AgentBackupStagingOptions? Staging { get; set; }

    public AgentLocalStorageOptions? LocalStorage { get; set; }

    public AgentCentralStorageOptions? CentralStorage { get; set; }

    public bool CentralUpload { get; set; } = true;

    public AgentPostgreSqlOptions? PostgreSql { get; set; }
    public Dictionary<string, BackupPlatform.BackupProviders.FileSystem.FileSystemRoot>? FileSources { get; set; }
    public double FileStagingSpaceMultiplier { get; set; } = 2.0;

    public TimeSpan? UploadStallTimeout { get; set; }
}

public sealed class AgentPostgreSqlOptions
{
    public string? ClientToolsDirectory { get; set; }
    public PostgreSqlBackupMode BackupMode { get; set; } = PostgreSqlBackupMode.Logical;

    public double StagingSpaceMultiplier { get; set; } = 2.0;
}

public sealed class AgentBackupStagingOptions
{
    public StagingMappingKind? Mapping { get; set; }

    public string? ServerDirectory { get; set; }

    public string? AgentDirectory { get; set; }

    public AgentStagingCleanupOptions? Cleanup { get; set; }
}

public sealed class AgentStagingCleanupOptions
{
    public bool? Enabled { get; set; }

    public TimeSpan? MinimumAge { get; set; }

    public TimeSpan? ScanInterval { get; set; }
}

public sealed class AgentLocalStorageOptions
{
    public string? RootDirectory { get; set; }

    public Dictionary<string, string>? Volumes { get; set; }
}

public sealed class AgentCentralStorageOptions
{
    public string? RootDirectory { get; set; }

    public string? TenantScope { get; set; }

    public bool RequireMount { get; set; }

    public string? ExpectedMountSource { get; set; }
    public string? ExpectedMountFsType { get; set; }
    public string? ExpectedMountUuid { get; set; }
    public string? ExpectedMountMarker { get; set; }
}
