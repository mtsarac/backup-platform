using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Storage;

public sealed class WorkspaceStorageBinding : ITenantOwned
{
    private WorkspaceStorageBinding()
    {
        TenantId = null!;
    }

    public WorkspaceStorageBinding(TenantId tenantId, Guid storageAreaId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        if (storageAreaId == Guid.Empty) throw new ArgumentException("A storage area is required.", nameof(storageAreaId));
        TenantId = tenantId;
        StorageAreaId = storageAreaId;
        CreatedAt = now.ToUniversalTime();
        UpdatedAt = CreatedAt;
    }

    public TenantId TenantId { get; private set; }
    public Guid StorageAreaId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Assign(Guid storageAreaId, DateTimeOffset now)
    {
        if (storageAreaId == Guid.Empty) throw new ArgumentException("A storage area is required.", nameof(storageAreaId));
        StorageAreaId = storageAreaId;
        UpdatedAt = now.ToUniversalTime();
    }
}
