using BackupPlatform.Application.Agents;
using BackupPlatform.Contracts.Discovery;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Discovery;

public enum RescanStatus
{
    Requested = 1,
    NotFound,
    Unsupported,
    Disabled,
    TooSoon,
    CredentialsRequired
}

public sealed record RescanOutcome(RescanStatus Status, DiscoveryAgentStatus? Agent = null, TimeSpan? RetryAfter = null);

public enum ReportStatus
{
    Applied = 1,
    Superseded,
    AgentNotFound,
    Invalid
}

public enum BindStatus
{
    Bound = 1,
    NotFound,
    Invalid,
    LoginGone
}

public sealed record BindOutcome(BindStatus Status, DiscoveryInstanceSummary? Instance = null, string? ReplacedCredentialReference = null);

public interface IDiscoveryStore
{
    Task<IReadOnlyList<DiscoveryAgentStatus>> ListAgentsAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<DiscoveryInstanceSummary>> ListInstancesAsync(TenantId tenantId, Guid? agentId, string? engine, bool includeMissing, CancellationToken cancellationToken);
    Task<DiscoveryInstanceDetail?> GetInstanceAsync(TenantId tenantId, Guid instanceId, CancellationToken cancellationToken);
    Task<RescanOutcome> RequestRescanAsync(TenantId tenantId, AgentId? agentId, Guid? instanceId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<DiscoveryAgentStatus?> ChangeSettingsAsync(TenantId tenantId, AgentId agentId, bool enabled, int scanIntervalMinutes, bool includeDocker, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BindOutcome> BindCredentialAsync(TenantId tenantId, Guid instanceId, string? credentialReference, bool integratedSecurity, bool encrypt, bool trustServerCertificate, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IDiscoveryPlatformStore
{
    Task<string?> GetDueReasonAsync(AgentIdentity caller, DateTimeOffset now, CancellationToken cancellationToken);
    Task<AgentDiscoveryPlan?> ClaimAsync(AgentIdentity caller, Guid scanId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ReportStatus> ApplyReportAsync(AgentIdentity caller, Guid scanId, AgentDiscoveryReport report, string sourcesJson, double jitter, DateTimeOffset now, CancellationToken cancellationToken);
}
