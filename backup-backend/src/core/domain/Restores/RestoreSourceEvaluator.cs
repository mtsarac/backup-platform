using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Restores;

public sealed record RestoreSourceDecision(RestoreSourceRejection? Rejection, RestoreSourceAccess? Access)
{
    public bool Eligible => Rejection is null;
    public static RestoreSourceDecision Reject(RestoreSourceRejection reason) => new(reason, null);
    public static RestoreSourceDecision Accept(RestoreSourceAccess access) => new(null, access);
}

public static class RestoreSourceEvaluator
{
    public static RestoreSourceDecision Evaluate(BackupArtifact artifact, BackupReplica replica, AgentId targetAgent, DateTimeOffset now, bool directStorage = false,
        bool allowChainTypes = false)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(targetAgent);
        var decision = Readability(artifact, replica, targetAgent, directStorage, allowChainTypes);
        if (decision.Rejection is RestoreSourceRejection.ReplicaNotFound or RestoreSourceRejection.BackupTypeUnsupported) return decision;
        return replica.Status == BackupReplicaStatus.Available || replica.Status == BackupReplicaStatus.DeletePending && replica.DeleteAfter > now
            ? decision
            : RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotRestorable);
    }

    public static RestoreSourceDecision Readability(BackupArtifact artifact, BackupReplica replica, AgentId targetAgent, bool directStorage = false,
        bool allowChainTypes = false)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(targetAgent);
        if (replica.ArtifactId != artifact.Id || replica.TenantId != artifact.TenantId) return RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotFound);
        if (!allowChainTypes && artifact.BackupType != BackupTypes.Full) return RestoreSourceDecision.Reject(RestoreSourceRejection.BackupTypeUnsupported);
        if (BackupArtifactEngine.Read(artifact.SourceMetadataJson) is null || BackupArtifactEngine.IsPhysical(artifact.SourceMetadataJson)) return RestoreSourceDecision.Reject(RestoreSourceRejection.BackupTypeUnsupported);
        if (replica.VerificationState != "Verified" || replica.VerifiedAt is null) return RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotVerified);
        if (replica.ChecksumAlgorithm != "sha256" || replica.Checksum.Length != 64) return RestoreSourceDecision.Reject(RestoreSourceRejection.ChecksumUnavailable);
        if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent)
        {
            return replica.OwningAgentId == targetAgent.Value
                ? RestoreSourceDecision.Accept(RestoreSourceAccess.AgentLocal)
                : RestoreSourceDecision.Reject(RestoreSourceRejection.AgentTransferRequired);
        }
        if (replica.ExecutionLocation != BackupStorageExecutionLocation.Backend)
            return RestoreSourceDecision.Reject(RestoreSourceRejection.NoAccessibleReplica);
        if (replica.StorageProvider == StorageProviderTypes.Central)
            return RestoreSourceDecision.Accept(RestoreSourceAccess.CentralStorage);
        return (StorageProviderTypes.External(replica.StorageProvider)) && replica.StorageConnectionId != Guid.Empty
            && Guid.TryParse(replica.StorageTarget, out var connectionId) && connectionId == replica.StorageConnectionId
            ? replica.StorageProvider is StorageProviderTypes.S3 or StorageProviderTypes.Smb || directStorage
                ? RestoreSourceDecision.Accept(RestoreSourceAccess.AgentDirect)
                : RestoreSourceDecision.Reject(RestoreSourceRejection.NoAccessibleReplica)
            : RestoreSourceDecision.Reject(RestoreSourceRejection.NoAccessibleReplica);
    }

    public static IReadOnlyList<BackupReplica> SelectCandidateReplicas(BackupArtifact artifact, AgentId targetAgent, DateTimeOffset now, bool directStorage = false,
        bool allowChainTypes = false) =>
        artifact.Replicas
            .Select(replica => (Replica: replica, Decision: Evaluate(artifact, replica, targetAgent, now, directStorage, allowChainTypes)))
            .Where(candidate => candidate.Decision.Eligible)
            .OrderBy(candidate => candidate.Replica.Status == BackupReplicaStatus.Available ? 0 : 1)
            .ThenBy(candidate => candidate.Decision.Access == RestoreSourceAccess.AgentLocal ? 0 : 1)
            .ThenBy(candidate => ReplicaRepairSourceEvaluator.GetProviderPriority(candidate.Replica.StorageProvider))
            .ThenByDescending(candidate => candidate.Replica.CreatedAt)
            .Select(candidate => candidate.Replica)
            .ToList();

    public static BackupReplica? SelectReplica(BackupArtifact artifact, AgentId targetAgent, DateTimeOffset now, bool directStorage = false, bool allowChainTypes = false) =>
        SelectCandidateReplicas(artifact, targetAgent, now, directStorage, allowChainTypes).FirstOrDefault();

    public static RestoreSourceRejection Explain(BackupArtifact artifact, AgentId targetAgent, DateTimeOffset now, bool directStorage = false, bool allowChainTypes = false)
    {
        var rejections = artifact.Replicas.Select(replica => Evaluate(artifact, replica, targetAgent, now, directStorage, allowChainTypes).Rejection).Where(r => r is not null).Select(r => r!.Value).ToArray();
        if (rejections.Length == 0) return RestoreSourceRejection.NoAccessibleReplica;
        if (rejections.Contains(RestoreSourceRejection.AgentTransferRequired)) return RestoreSourceRejection.AgentTransferRequired;
        return rejections.Min();
    }
}
