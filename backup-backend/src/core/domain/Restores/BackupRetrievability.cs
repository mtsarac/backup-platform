using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Restores;

public static class BackupRetrievability
{
    public static bool CanStillBeRetrieved(BackupArtifact artifact, BackupReplica replica, AgentId jobAgent, bool jobAgentRevoked)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(jobAgent);
        return IsReadable(RestoreSource.From(artifact, replica), jobAgent, jobAgentRevoked);
    }

    public static bool CanBeRestored(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked, bool directStorage, DateTimeOffset now) =>
        source.Status == BackupReplicaStatus.Available && IsReadable(source, jobAgent, jobAgentRevoked)
        && RestoreSourceEvaluator.Evaluate(source, jobAgent, now, directStorage, allowChainTypes: true).Eligible;

    public static bool CanBeDownloaded(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked) =>
        source.Status == BackupReplicaStatus.Available && IsReadable(source, jobAgent, jobAgentRevoked);

    private static bool IsReadable(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked) =>
        source.VerificationState == "Verified" && source.ChecksumAlgorithm == "sha256" && source.ChecksumLength == 64
        && BackupArtifactEngine.Read(source.SourceMetadataJson) is not null
        && (source.ExecutionLocation == BackupStorageExecutionLocation.Backend || !jobAgentRevoked && source.OwningAgentId == jobAgent.Value);
}
