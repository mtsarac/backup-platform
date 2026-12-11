using System.Security.Cryptography;
using BackupPlatform.Encryption;

namespace BackupPlatform.Agent.Core.Backup;

public sealed class EncryptingArtifactPreparer : IArtifactPreparer
{
    public const string Algorithm = "bpe-v2/AES-256-GCM-STREAM";

    public async Task<PreparedArtifact> PrepareAsync(ArtifactPreparationInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var wrapKeys = input.Encryption?.Recipients ?? [];
        if (input.Encryption is { Required: true } && wrapKeys.Count == 0)
        {
            throw new InvalidOperationException("Encryption is required for this backup but no recipient keys were provided.");
        }

        if (wrapKeys.Count == 0)
        {
            return await new PassThroughArtifactPreparer().PrepareAsync(input, cancellationToken).ConfigureAwait(false);
        }

        var staging = input.Staging;
        var outputName = input.SourceFileName + ".bpe";
        var sourcePath = staging.FilePath(input.SourceFileName);
        var outputPath = staging.FilePath(outputName);
        ArtifactSeal? seal;
        try
        {
            await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            await using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await BpeEncryptor.EncryptAsync(source, output, source.Length, wrapKeys, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            await using var written = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var recipients = await BpeDecryptor.ReadRecipientsAsync(written, cancellationToken).ConfigureAwait(false);
            var wrap = recipients.FirstOrDefault(recipient => recipient.Type == BpeRecipientType.TenantWrap)
                ?? throw new InvalidOperationException("The encrypted artifact has no tenant wrap recipient.");
            seal = new ArtifactSeal(wrap.KeyId, wrap.KeyVersion, wrap.WrappedDek,
                [.. recipients.Select(recipient => new ArtifactRecipientRef(recipient.Type.WireName(), recipient.KeyId, recipient.KeyVersion))]);
        }
        catch
        {
            staging.TryDeleteFile(outputName);
            throw;
        }

        return new PreparedArtifact(outputName, IsSourceFile: false, [new ArtifactTransform(ArtifactTransformKind.Encryption, Algorithm)], seal);
    }
}
