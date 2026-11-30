using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Application.Agents;

public interface IAgentUpdateManifestStore
{
    /// <summary>Stores a release from a stream: the package is copied to disk through a hash in fixed-size chunks, so memory does not grow with the package. Throws <see cref="AgentUpdatePackageMismatchException"/> when its size or SHA-256 differs from the manifest.</summary>
    Task SaveManifestAsync(AgentUpdateManifest manifest, Stream package, CancellationToken cancellationToken = default);
    Task<AgentUpdateManifest?> GetLatestManifestAsync(string platform, CancellationToken cancellationToken = default);
    Task<bool> SetRetiredAsync(string platform, string version, bool retired, CancellationToken cancellationToken = default);
    /// <summary>The release package as a read stream the caller disposes (served to the agent without loading it into memory), or null when the release does not exist.</summary>
    Stream? OpenPackage(string platform, string version);
}

public sealed class AgentUpdateConflictException() : InvalidOperationException("A different immutable release already uses this platform and version.");

public sealed class AgentUpdatePackageMismatchException(string code) : InvalidOperationException("Release package does not match its manifest.")
{
    /// <summary>The API error code: package_size_mismatch or package_hash_mismatch.</summary>
    public string Code { get; } = code;
}
