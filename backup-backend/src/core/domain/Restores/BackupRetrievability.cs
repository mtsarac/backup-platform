using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Restores;

public static class BackupRetrievability
{
    public static bool CanStillBeRetrieved(BackupArtifact artifact, BackupReplica replica, AgentId jobAgent, bool jobAgentRevoked, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(jobAgent);
        return IsReadable(RestoreSource.From(artifact, replica), jobAgent, jobAgentRevoked, now);
    }

    public static bool CountsAsDeletionEvidence(BackupArtifact artifact, BackupReplica replica, AgentId jobAgent, bool jobAgentRevoked)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(jobAgent);
        var source = RestoreSource.From(artifact, replica);
        return SoundCopy.IsSoundIgnoringGrace(source) && IsReadableLocation(source, jobAgent, jobAgentRevoked);
    }

    public static bool CanBeRestored(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked, bool directStorage, DateTimeOffset now) =>
        IsReadable(source, jobAgent, jobAgentRevoked, now)
        && RestoreSourceEvaluator.Evaluate(source, jobAgent, now, directStorage, allowChainTypes: true).Eligible;

    public static bool CanBeDownloaded(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked, DateTimeOffset now) =>
        IsReadable(source, jobAgent, jobAgentRevoked, now);

    private static bool IsReadable(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked, DateTimeOffset now) =>
        SoundCopy.IsSound(source, now) && IsReadableLocation(source, jobAgent, jobAgentRevoked);

    private static bool IsReadableLocation(in RestoreSource source, AgentId jobAgent, bool jobAgentRevoked) =>
        BackupArtifactEngine.Read(source.SourceMetadataJson) is not null
        && (source.ExecutionLocation == BackupStorageExecutionLocation.Backend || !jobAgentRevoked && source.OwningAgentId == jobAgent.Value);
}
