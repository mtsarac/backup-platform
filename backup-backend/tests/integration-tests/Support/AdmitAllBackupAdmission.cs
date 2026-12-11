using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.IntegrationTests;

internal sealed class AdmitAllBackupAdmission : IBackupAdmissionPolicy
{
    public static AdmitAllBackupAdmission Instance { get; } = new();

    public Task<BackupAdmissionDecision> AdmitNewRunAsync(BackupAdmissionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(BackupAdmissionDecision.Admitted);

    public Task ReleaseAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken) => Task.CompletedTask;
}
