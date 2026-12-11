using System.Security.Cryptography;

namespace BackupPlatform.Encryption;

public static class BpeKeyId
{
    public static string FromSpki(ReadOnlySpan<byte> spki) => Convert.ToHexStringLower(SHA256.HashData(spki)[..16]);
}
