using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.Agent.Host;

public sealed class AgentBackupOptions
{
    public const string SectionName = "Backup";

    public AgentBackupStagingOptions? Staging { get; set; }

    public AgentLocalStorageOptions? LocalStorage { get; set; }

    public AgentPostgreSqlOptions? PostgreSql { get; set; }
    public Dictionary<string, BackupPlatform.BackupProviders.FileSystem.FileSystemRoot>? FileSources { get; set; }
    public double FileStagingSpaceMultiplier { get; set; } = 2.0;

    public TimeSpan? UploadStallTimeout { get; set; }
}

public sealed class AgentPostgreSqlOptions
{
    public string? ClientToolsDirectory { get; set; }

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
