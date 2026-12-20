using BackupPlatform.Domain.Identity;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Application.Backups;

public interface IWorkspaceStorageResolver
{
    IStorageProvider? Resolve(TenantId workspaceId);
}
