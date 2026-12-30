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

public readonly record struct RestoreSource(string BackupType, string SourceMetadataJson, BackupReplicaStatus Status, DateTimeOffset? DeleteAfter,
    string VerificationState, DateTimeOffset? VerifiedAt, string ChecksumAlgorithm, int ChecksumLength, BackupStorageExecutionLocation ExecutionLocation,
    Guid? OwningAgentId, string StorageProvider, string StorageTarget, Guid StorageConnectionId,
    string Checksum, long SizeBytes, string ArtifactChecksum, long ArtifactSizeBytes, string ArtifactChecksumAlgorithm)
{
    public static RestoreSource From(BackupArtifact artifact, BackupReplica replica) => new(artifact.BackupType, artifact.SourceMetadataJson, replica.Status,
        replica.DeleteAfter, replica.VerificationState, replica.VerifiedAt, replica.ChecksumAlgorithm, replica.Checksum.Length, replica.ExecutionLocation,
        replica.OwningAgentId, replica.StorageProvider, replica.StorageTarget, replica.StorageConnectionId,
        replica.Checksum, replica.SizeBytes, artifact.ArtifactChecksum, artifact.SizeBytes, artifact.ChecksumAlgorithm);
}

public static class RestoreSourceEvaluator
{
    public static RestoreSourceDecision Evaluate(BackupArtifact artifact, BackupReplica replica, AgentId targetAgent, DateTimeOffset now, bool directStorage = false,
        bool allowChainTypes = false)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(targetAgent);
        if (replica.ArtifactId != artifact.Id || replica.TenantId != artifact.TenantId) return RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotFound);
        return Evaluate(RestoreSource.From(artifact, replica), targetAgent, now, directStorage, allowChainTypes);
    }

    public static RestoreSourceDecision Evaluate(in RestoreSource source, AgentId targetAgent, DateTimeOffset now, bool directStorage = false,
        bool allowChainTypes = false)
    {
        if (!allowChainTypes && source.BackupType != BackupTypes.Full) return RestoreSourceDecision.Reject(RestoreSourceRejection.BackupTypeUnsupported);
        if (BackupArtifactEngine.Read(source.SourceMetadataJson) is null || BackupArtifactEngine.IsPhysical(source.SourceMetadataJson)) return RestoreSourceDecision.Reject(RestoreSourceRejection.BackupTypeUnsupported);
        if (!SoundCopy.HasUsableState(source, now))
            return RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotRestorable);
        if (!SoundCopy.IsVerified(source)) return RestoreSourceDecision.Reject(RestoreSourceRejection.ReplicaNotVerified);
        if (!SoundCopy.HasMatchingChecksum(source)) return RestoreSourceDecision.Reject(RestoreSourceRejection.ChecksumUnavailable);
        if (source.ExecutionLocation == BackupStorageExecutionLocation.Agent)
        {
            return source.OwningAgentId == targetAgent.Value
                ? RestoreSourceDecision.Accept(RestoreSourceAccess.AgentLocal)
                : RestoreSourceDecision.Reject(RestoreSourceRejection.AgentTransferRequired);
        }
        if (source.ExecutionLocation != BackupStorageExecutionLocation.Backend)
            return RestoreSourceDecision.Reject(RestoreSourceRejection.NoAccessibleReplica);
        if (source.StorageProvider == StorageProviderTypes.Central)
            return RestoreSourceDecision.Accept(RestoreSourceAccess.CentralStorage);
        return (StorageProviderTypes.External(source.StorageProvider)) && source.StorageConnectionId != Guid.Empty
            && Guid.TryParse(source.StorageTarget, out var connectionId) && connectionId == source.StorageConnectionId
            ? source.StorageProvider is StorageProviderTypes.S3 or StorageProviderTypes.Smb || directStorage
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
