using BackupPlatform.Application.Agents;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Credentials;

public sealed record AgentCredentialRecord(
    AgentCredential Credential,
    AgentStatus AgentStatus,
    int AgentCredentialGeneration,
    TenantId AgentTenantId,
    bool AgentCertificateBound = false);

public sealed record RotationBeginCommit(RotationBeginOutcome Outcome, NewAgentCredential? Issued, Guid? ReplacedPendingCredentialId);

public sealed record RotationConfirmCommit(RotationConfirmOutcome Outcome, int CredentialGeneration, Guid? SupersededCredentialId);

public sealed record AgentRevocationCommit(bool Changed, int RevokedCredentialCount);

public interface IAgentRegistryStore
{
    Task<AgentCredentialRecord?> FindCredentialAsync(Guid credentialId, CancellationToken cancellationToken);

    Task<RotationBeginCommit> BeginRotationAsync(
        AgentIdentity caller, DateTimeOffset now, TimeSpan pendingLifetime, CancellationToken cancellationToken);

    Task<RotationConfirmCommit> ConfirmRotationAsync(AgentIdentity caller, DateTimeOffset now, CancellationToken cancellationToken);

    Task BindCertificateAsync(TenantId tenantId, AgentId agentId, CancellationToken cancellationToken);

    Task RecordCertificateIssuedAsync(TenantId tenantId, AgentId agentId, Guid credentialId, string serialNumber, DateTimeOffset expiresAt, DateTimeOffset now, CancellationToken cancellationToken);

    Task<AgentRevocationCommit?> RevokeAgentAsync(TenantId tenantId, AgentId agentId, UserId? actor, DateTimeOffset now, CancellationToken cancellationToken);
}
