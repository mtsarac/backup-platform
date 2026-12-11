using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Agents;

public sealed record AgentIdentity(AgentId AgentId, TenantId TenantId, Guid CredentialId, int CredentialGeneration);

public interface ICurrentAgent
{
    AgentIdentity? Identity { get; }
}
