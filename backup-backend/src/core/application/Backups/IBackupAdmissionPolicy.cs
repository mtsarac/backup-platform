using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Application.Backups;

public sealed record BackupAdmissionRequest(TenantId TenantId, Guid JobId, Guid RunId, string TriggerType, DateTimeOffset Now)
{
    public BackupConfiguration? Configuration { get; init; }
}

public sealed record BackupAdmissionDecision(bool Allowed, string? DenialCode)
{
    public static BackupAdmissionDecision Admitted { get; } = new(true, null);

    public static BackupAdmissionDecision Denied(string code) => new(false, code);
}

public interface IBackupAdmissionPolicy
{
    Task<BackupAdmissionDecision> AdmitNewRunAsync(BackupAdmissionRequest request, CancellationToken cancellationToken);

    Task ReleaseAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken);
}
