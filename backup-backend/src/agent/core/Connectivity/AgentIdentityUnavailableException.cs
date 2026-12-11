namespace BackupPlatform.Agent.Core.Connectivity;

public sealed class AgentIdentityUnavailableException : Exception
{
    public AgentIdentityUnavailableException(string message) : base(message) { }

    public AgentIdentityUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}
