using System.Security.Cryptography;

namespace BackupPlatform.StorageProviders.Abstractions;

public static class StorageFingerprint
{
    public static string Normalize(string? fingerprint)
    {
        Validate(fingerprint);
        var value = fingerprint!.Trim();
        if (value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            value = value["SHA256:".Length..];
        return value;
    }

    public static void Validate(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
            throw new ArgumentException("Host key fingerprint cannot be empty.", nameof(fingerprint));
        var trimmed = fingerprint.Trim();
        var base64Part = trimmed.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)
            ? trimmed["SHA256:".Length..]
            : trimmed;
        var padded = base64Part.PadRight((base64Part.Length + 3) / 4 * 4, '=');
        Span<byte> buffer = stackalloc byte[32];
        if (!Convert.TryFromBase64String(padded, buffer, out var bytesWritten) || bytesWritten != 32)
            throw new ArgumentException("Host key fingerprint must be a valid standard 32-byte Base64 SHA256 digest.", nameof(fingerprint));
    }

    public static bool Matches(string expectedFingerprint, byte[] actualBytes)
    {
        ArgumentNullException.ThrowIfNull(actualBytes);
        var normalizedExpected = Normalize(expectedFingerprint);
        var actualDigest = SHA256.HashData(actualBytes);
        var padded = normalizedExpected.PadRight((normalizedExpected.Length + 3) / 4 * 4, '=');
        var expectedBytes = Convert.FromBase64String(padded);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualDigest);
    }

    public static bool TryCanonicalizeConnectionValue(string? fingerprint, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(fingerprint) || !fingerprint.StartsWith("SHA256:", StringComparison.Ordinal)) return false;
        var encoded = fingerprint[7..];
        Span<byte> decoded = stackalloc byte[32];
        var padded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
        if (!Convert.TryFromBase64String(padded, decoded, out var length) || length != 32
            || Convert.ToBase64String(decoded).TrimEnd('=') != encoded.TrimEnd('=')) return false;
        canonical = "SHA256:" + encoded.TrimEnd('=');
        return true;
    }
}
