using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public sealed class ReplicaRepairRefusal : ITenantOwned
{
    private ReplicaRepairRefusal()
    {
        TenantId = null!;
        StorageProvider = null!;
        Code = null!;
    }

    public ReplicaRepairRefusal(Guid id, TenantId tenantId, Guid artifactId, Guid storageConnectionId, string storageProvider, string code, DateTimeOffset refusedAt)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(artifactId);
        ArgumentNullException.ThrowIfNull(tenantId);
        BackupGuard.Reference(storageProvider);
        BackupGuard.Reference(code);
        Id = id;
        TenantId = tenantId;
        ArtifactId = artifactId;
        StorageConnectionId = storageConnectionId;
        StorageProvider = storageProvider;
        Code = code;
        RefusedAt = BackupGuard.Timestamp(refusedAt);
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid ArtifactId { get; private set; }
    public Guid StorageConnectionId { get; private set; }
    public string StorageProvider { get; private set; }
    public string Code { get; private set; }
    public DateTimeOffset RefusedAt { get; private set; }

    public bool Record(string code, DateTimeOffset refusedAt)
    {
        BackupGuard.Reference(code);
        var changed = !string.Equals(Code, code, StringComparison.Ordinal);
        Code = code;
        RefusedAt = BackupGuard.Timestamp(refusedAt);
        return changed;
    }
}
