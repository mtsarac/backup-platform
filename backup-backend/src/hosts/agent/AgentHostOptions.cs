using BackupPlatform.Agent.Core.Connectivity;

namespace BackupPlatform.Agent.Host;

public sealed class AgentHostOptions
{
    public const string SectionName = "Agent";

    public AgentBackendOptions Backend { get; set; } = new();

    public string? CredentialStoreDirectory { get; set; }

    public AgentConnectivityOptions Connectivity { get; set; } = new();

    public AgentBackupOptions? Backup { get; set; }
}

public sealed class AgentBackendOptions
{
    public string? BaseUri { get; set; }
}
