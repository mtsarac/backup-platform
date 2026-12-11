using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Agent.Core.Tasks;

public interface IDeleteReplicaProviderResolver
{
    DeleteReplicaProviderResolution Resolve(string provider, string target);
}

public sealed record DeleteReplicaProviderResolution(IStorageProvider? Provider, string? FailureCode);
