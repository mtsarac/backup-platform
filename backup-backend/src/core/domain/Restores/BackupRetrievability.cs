using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Domain.Restores;

public static class BackupRetrievability
{
    public static bool CanStillBeRetrieved(BackupArtifact artifact, BackupReplica replica, AgentId jobAgent)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(replica);
        ArgumentNullException.ThrowIfNull(jobAgent);
        return replica.VerificationState == "Verified" && replica.ChecksumAlgorithm == "sha256" && replica.Checksum.Length == 64
            && BackupArtifactEngine.Read(artifact.SourceMetadataJson) is not null
            && (replica.ExecutionLocation == BackupStorageExecutionLocation.Backend || replica.OwningAgentId == jobAgent.Value);
    }
}
