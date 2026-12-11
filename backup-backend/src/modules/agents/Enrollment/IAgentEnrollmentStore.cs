using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Agents.Credentials;

namespace BackupPlatform.Agents.Enrollment;

public enum EnrollmentCommit
{
    Enrolled = 1,
    TokenUnavailable = 2,
    InstallationConflict = 3
}

public interface IAgentEnrollmentStore
{
    Task<EnrollmentPolicyState?> GetPolicyAsync(TenantId tenantId, CancellationToken cancellationToken);

    Task<EnrollmentPolicyChanged?> SetPolicyAsync(
        TenantId tenantId, bool isEnabled, UserId actor, AuditActorKind actorKind, DateTimeOffset now, CancellationToken cancellationToken);

    Task AddTokenAsync(EnrollmentToken token, CancellationToken cancellationToken);

    Task<IReadOnlyList<EnrollmentToken>> ListActiveTokensAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);

    Task<bool> RevokeTokenAsync(TenantId tenantId, Guid tokenId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<EnrollmentToken?> FindTokenAsync(Guid tokenId, CancellationToken cancellationToken);

    Task<EnrollmentToken?> FindTenantTokenAsync(TenantId tenantId, Guid tokenId, CancellationToken cancellationToken);

    Task<EnrollmentCommit> EnrollAsync(
        Guid tokenId, TenantId tenantId, Agent agent, AgentCredential credential, DateTimeOffset now, CancellationToken cancellationToken);
}
