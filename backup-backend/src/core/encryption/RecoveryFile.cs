using System.Security.Cryptography;

namespace BackupPlatform.Encryption;

public sealed class RecoveryFileException : Exception
{
    public RecoveryFileException(string message)
        : base(message)
    {
    }

    public RecoveryFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class RecoveryFile
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int CodeLength = 32;
    private const int GroupSize = 4;
    private const int PbeIterations = 600_000;

    private static readonly PbeParameters Pbe = new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, PbeIterations);

    public static string GenerateCode()
    {
        var characters = RandomNumberGenerator.GetString(Alphabet, CodeLength);
        return string.Join('-', Enumerable.Range(0, CodeLength / GroupSize).Select(index => characters.AsSpan(index * GroupSize, GroupSize).ToString()));
    }

    public static string NormalizeCode(string? code) =>
        new((code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static string Encrypt(RSA key, string code)
    {
        ArgumentNullException.ThrowIfNull(key);
        var normalized = NormalizeCode(code);
        if (normalized.Length == 0) throw new RecoveryFileException("A recovery code is required.");
        return key.ExportEncryptedPkcs8PrivateKeyPem(normalized, Pbe);
    }

    public static RSA Import(string pem, string? code)
    {
        var normalized = NormalizeCode(code);
        if (normalized.Length == 0) throw new RecoveryFileException("A recovery code is required.");
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromEncryptedPem(pem, normalized);
            return rsa;
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            rsa.Dispose();
            throw new RecoveryFileException("The recovery code is wrong or the recovery file is damaged.", exception);
        }
    }
}
