using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;

namespace BackupPlatform.Infrastructure.Backups;

internal interface ITransactionBoundBackupAdmission
{
    Task<BackupAdmissionDecision> AdmitAsync(PlatformDbContext context, BackupAdmissionRequest request, CancellationToken cancellationToken);
}

internal static class BackupAdmissionGate
{
    public static Task<BackupAdmissionDecision> AdmitAsync(
        IBackupAdmissionPolicy policy, PlatformDbContext context, BackupAdmissionRequest request, CancellationToken cancellationToken) =>
        policy is ITransactionBoundBackupAdmission bound
            ? bound.AdmitAsync(context, request, cancellationToken)
            : policy.AdmitNewRunAsync(request, cancellationToken);

    public static Task ReleaseAfterFailureAsync(IBackupAdmissionPolicy policy, TenantId tenantId, Guid runId) =>
        policy is ITransactionBoundBackupAdmission ? Task.CompletedTask : policy.ReleaseAsync(tenantId, runId, CancellationToken.None);
}
