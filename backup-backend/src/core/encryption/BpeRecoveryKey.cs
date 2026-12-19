using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace BackupPlatform.Encryption;

public sealed record BpeRecoveryCeremony(string PublicKeyPem, string KeyId, int Threshold, IReadOnlyList<string> Shares);

public static partial class BpeRecoveryKey
{
    public const int DefaultBits = 4096;
    public const int DefaultThreshold = 3;
    public const int DefaultShares = 5;
    private const int MinBits = 4096;

    [GeneratedRegex(@"^recovery-share-(?<index>[0-9]+)-of-(?<total>[0-9]+)\.bpshare$", RegexOptions.CultureInvariant)]
    private static partial Regex ShareFileNamePattern();

    public static BpeRecoveryCeremony Generate(int bits = DefaultBits, int threshold = DefaultThreshold, int total = DefaultShares)
    {
        if (bits < MinBits)
        {
            throw new ArgumentOutOfRangeException(nameof(bits), $"Recovery keys must be at least {MinBits} bits.");
        }

        using var rsa = RSA.Create(bits);
        var pkcs8 = rsa.ExportPkcs8PrivateKey();
        try
        {
            var shares = RecoveryShares.Split(pkcs8, threshold, total);
            var keyId = BpeKeyId.FromSpki(rsa.ExportSubjectPublicKeyInfo());
            using (var check = FromShares([.. shares.TakeLast(threshold)]))
            {
                if (BpeKeyId.FromSpki(check.ExportSubjectPublicKeyInfo()) != keyId)
                {
                    throw new BpeShareException("Self-check failed: the shares do not reconstruct the generated key.");
                }
            }

            return new BpeRecoveryCeremony(rsa.ExportSubjectPublicKeyInfoPem(), keyId, threshold, shares);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    public static RSA FromShares(IReadOnlyList<string> shares)
    {
        var pkcs8 = RecoveryShares.Combine(shares);
        try
        {
            var rsa = RSA.Create();
            try
            {
                rsa.ImportPkcs8PrivateKey(pkcs8, out _);
                return rsa;
            }
            catch (CryptographicException)
            {
                rsa.Dispose();
                throw new BpeShareException("The reconstructed secret is not an RSA private key.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    public static async Task<RSA> FromShareFilesAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var files = paths.Select(path => (Path: path, Match: ShareFileNamePattern().Match(Path.GetFileName(path)))).ToArray();
        if (files.Length == 0)
        {
            throw new BpeShareException($"At least {RecoveryShares.MinShares} shares are required.");
        }

        if (files.Any(file => !file.Match.Success))
        {
            throw new BpeShareException("Every share file must be named recovery-share-N-of-M.bpshare.");
        }

        var total = GroupValue(files[0].Match, "total");
        if (files.Any(file => GroupValue(file.Match, "total") != total))
        {
            throw new BpeShareException("The shares belong to different recovery kits.");
        }

        var indexes = files.Select(file => GroupValue(file.Match, "index")).ToArray();
        if (indexes.Distinct().Count() != indexes.Length)
        {
            throw new BpeShareException("The same share was supplied more than once.");
        }

        if (indexes.Any(index => index < 1 || index > total))
        {
            throw new BpeShareException($"Every share file name must have a number between 1 and {total}.");
        }

        var shares = new List<string>();
        foreach (var file in files)
        {
            shares.Add(await File.ReadAllTextAsync(file.Path, cancellationToken).ConfigureAwait(false));
        }

        return FromShares(shares);
    }

    private static int GroupValue(Match match, string group) =>
        int.TryParse(match.Groups[group].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new BpeShareException("A share file name has an invalid number.");
}
