using System.Security.Cryptography;

namespace BackupPlatform.Encryption;

/// <summary>Writes an offline recovery kit: the public PEM the platform may hold plus one file per Shamir share. The private key is never written in one piece.</summary>
public static class RecoveryKit
{
    public const string PublicKeyFileName = "recovery-public.pem";

    private static string ShareFileName(int number, int total) => $"recovery-share-{number}-of-{total}.bpshare";

    /// <summary>Creates the directory and every file with <see cref="FileMode.CreateNew"/>: an existing kit or share is never overwritten. Files written so far are removed when a later write fails.</summary>
    /// <returns>The written paths, shares first and the public PEM last.</returns>
    public static async Task<IReadOnlyList<string>> WriteAsync(string directory, BpeRecoveryCeremony ceremony, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        var written = new List<string>();
        try
        {
            for (var index = 0; index < ceremony.Shares.Count; index++)
            {
                var path = Path.Combine(directory, ShareFileName(index + 1, ceremony.Shares.Count));
                await WriteNewAsync(path, ShamirSecretSharing.ToText(ceremony.Shares[index]) + "\n", ownerOnly: true, cancellationToken);
                written.Add(path);
            }

            var publicPath = Path.Combine(directory, PublicKeyFileName);
            await WriteNewAsync(publicPath, ceremony.PublicKeyPem, ownerOnly: false, cancellationToken);
            written.Add(publicPath);
            return written;
        }
        catch
        {
            written.ForEach(File.Delete);
            throw;
        }
    }

    public static async Task WriteNewAsync(string path, string content, bool ownerOnly, CancellationToken cancellationToken = default)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        // Windows has no POSIX mode bits; the operator must protect the output directory with an ACL there.
        if (ownerOnly && !OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var stream = new FileStream(path, options);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }
}
