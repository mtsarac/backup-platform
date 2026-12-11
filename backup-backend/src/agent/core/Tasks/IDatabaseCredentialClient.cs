using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Identity;
using BackupPlatform.Contracts.Agents;

namespace BackupPlatform.Agent.Core.Tasks;

public interface IDatabaseCredentialClient
{
    Task<AgentBackendResult<DatabaseCredentialResponse>> ResolveAsync(AgentLocalIdentity identity, string reference, CancellationToken cancellationToken);
}
