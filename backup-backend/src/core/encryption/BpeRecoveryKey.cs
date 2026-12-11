using System.Security.Cryptography;

namespace BackupPlatform.Encryption;

public sealed record BpeRecoveryCeremony(string PublicKeyPem, string KeyId, int Threshold, IReadOnlyList<byte[]> Shares);

public static class BpeRecoveryKey
{
    public const int DefaultBits = 4096;
    public const int DefaultThreshold = 3;
    public const int DefaultShares = 5;
    private const int MinBits = 4096;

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
            var shares = ShamirSecretSharing.Split(pkcs8, threshold, total);
            var keyId = BpeKeyId.FromSpki(rsa.ExportSubjectPublicKeyInfo());
            using (var check = FromShares(shares.TakeLast(threshold).ToArray()))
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

    public static RSA FromShares(IReadOnlyList<byte[]> shares)
    {
        var pkcs8 = ShamirSecretSharing.Combine(shares);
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
        var shares = new List<byte[]>();
        foreach (var path in paths)
        {
            shares.Add(ShamirSecretSharing.FromText(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)));
        }

        return FromShares(shares);
    }
}
