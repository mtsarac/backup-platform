using BackupPlatform.Domain.Identity;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Application.Backups;

public sealed record BackupManagedStorage(string Name, StorageProviderId ProviderId, TenantId? TenantScope, IStorageProvider Provider);

public interface IBackupStorageResolver
{
    IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget);

    IReadOnlyList<BackupManagedStorage> ManagedStorages { get; }
}
