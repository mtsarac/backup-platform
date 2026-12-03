using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Platform;

public enum TenantPurgeOutcome
{
    Completed = 1,
    TenantNotFound,
    NotDeleting,
    ConfirmationMismatch,
    ReplicasPending,
    SecretsUnverifiable
}

/// <summary>Removes everything a tenant owns once its replicas are gone; audit history is kept. Platform administrators only.</summary>
public interface ITenantPurgeService
{
    Task<TenantPurgeOutcome> CompleteAsync(TenantId tenantId, string? confirmation, bool force, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
}
