using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Tasks;

public interface ITaskStorageProviderFactory
{
    IStorageProvider CreateBackup(BackupTaskSnapshot task, BackupDestinationContract destination);
    IStorageProvider CreateRestore(RestoreTaskSnapshot task, RestoreTaskPart part);
    IStorageProvider CreateScoped(DirectStorageScope scope);
}

public sealed record DirectStorageScope(string AccessPath, Guid LeaseToken, Guid TenantId, Guid ConnectionId, string ProviderType);

public interface IScopedDriveRecordSource
{
    Task<TaskStorageCatalogRecord?> FindRecordAsync(StorageObjectKey key, CancellationToken cancellationToken);
}
