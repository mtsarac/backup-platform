using BackupPlatform.Agent.Core.Identity;

namespace BackupPlatform.Agent.Core.Connectivity;

public interface ICapabilityRevisionSource
{
    string? GetRevision();

    Task<bool> SyncAsync(AgentLocalIdentity identity, CancellationToken cancellationToken) => Task.FromResult(false);
}

public sealed class NullCapabilityRevisionSource : ICapabilityRevisionSource
{
    public string? GetRevision() => null;
}
