using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public interface IReplicaMissingReporter
{
    Task ReportMissingAsync(TenantId tenantId, Guid replicaId, CancellationToken cancellationToken, string method = BackupPlatform.Domain.Backups.BackupReplica.MissingVerificationMethod);
}
