namespace BackupPlatform.Agent.Core.Restore;

public interface IArtifactKeyClient
{
    Task<byte[]> UnwrapAsync(Guid attemptId, Guid leaseToken, Guid restoreOperationId, Guid artifactId, CancellationToken cancellationToken);
}

public sealed class ArtifactKeyUnavailableException(string message) : Exception(message);
