using BackupPlatform.Application.Agents;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.Application.Backups;

public interface IAgentReplicaDeletionStore
{
    Task<DeleteReplicaTaskSnapshot?> ClaimAsync(AgentIdentity identity, DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken);
    Task<DeleteReplicaLeaseResponse?> RenewAsync(AgentIdentity identity, Guid replicaId, DeleteReplicaLeaseRequest request,
        DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken);
    Task<DeletionStorageTarget?> AuthorizeStorageAsync(AgentIdentity identity, Guid replicaId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupMutationResult> CompleteAsync(AgentIdentity identity, Guid replicaId, DeleteReplicaCompletionRequest request,
        DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed record DeletionStorageTarget(string StorageProvider, Guid StorageConnectionId, string ObjectKey, DateTimeOffset LeaseExpiresAt);
