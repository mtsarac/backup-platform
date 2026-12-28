using Microsoft.Extensions.Configuration;

namespace BackupPlatform.Agent.Host;

public sealed record AgentReadyFolders(string Restore, string Storage, string? DiskFolder = null)
{
    public static AgentReadyFolders? From(IConfiguration configuration)
    {
        var staging = configuration["Agent:Backup:Staging:AgentDirectory"];
        if (string.IsNullOrWhiteSpace(staging)) return null;
        var state = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging)));
        return state is null ? null : new AgentReadyFolders(Path.Combine(state, "restored"), Path.Combine(state, "storage"), configuration["Agent:Backup:DiskFolder"]);
    }
}
