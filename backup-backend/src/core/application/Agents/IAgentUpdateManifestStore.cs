using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Application.Agents;

public interface IAgentUpdateManifestStore
{
    Task SaveManifestAsync(AgentUpdateManifest manifest, Stream package, CancellationToken cancellationToken = default);
    Task<AgentUpdateManifest?> GetLatestManifestAsync(string platform, CancellationToken cancellationToken = default);
    Task<bool> SetRetiredAsync(string platform, string version, bool retired, CancellationToken cancellationToken = default);
    Stream? OpenPackage(string platform, string version);
}

public sealed class AgentUpdateConflictException() : InvalidOperationException("A different immutable release already uses this platform and version.");

public sealed class AgentUpdatePackageMismatchException(string code) : InvalidOperationException("Release package does not match its manifest.")
{
    public string Code { get; } = code;
}
