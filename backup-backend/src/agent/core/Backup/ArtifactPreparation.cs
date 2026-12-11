using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Encryption;

namespace BackupPlatform.Agent.Core.Backup;

public sealed record ArtifactEncryption(bool Required, IReadOnlyList<BpeRecipient> Recipients);

public sealed record ArtifactPreparationInput(
    AgentStagingDirectory Staging,
    string SourceFileName,
    DatabaseBackupType BackupType,
    AppliedFullBackupOptions AppliedOptions,
    ArtifactEncryption? Encryption = null);

public sealed record PreparedArtifact(string FileName, bool IsSourceFile, IReadOnlyList<ArtifactTransform> Transforms, ArtifactSeal? Seal = null);

public interface IArtifactPreparer
{
    Task<PreparedArtifact> PrepareAsync(ArtifactPreparationInput input, CancellationToken cancellationToken);
}

public sealed class PassThroughArtifactPreparer : IArtifactPreparer
{
    public Task<PreparedArtifact> PrepareAsync(ArtifactPreparationInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new PreparedArtifact(input.SourceFileName, IsSourceFile: true, []));
    }
}
