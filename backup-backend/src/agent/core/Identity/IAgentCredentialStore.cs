namespace BackupPlatform.Agent.Core.Identity;

public interface IAgentCredentialStore
{
    Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken);

    Task DeleteAsync(CancellationToken cancellationToken);
}

public sealed class AgentCredentialStoreException : Exception
{
    public AgentCredentialStoreException(string message) : base(message) { }

    public AgentCredentialStoreException(string message, Exception innerException) : base(message, innerException) { }
}
