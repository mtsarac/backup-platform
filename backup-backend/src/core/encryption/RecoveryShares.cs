using System.Globalization;
using System.Numerics;
using SecretSharingDotNet.Cryptography;
using SecretSharingDotNet.Cryptography.SecureInput;
using SecretSharingDotNet.Cryptography.ShamirsSecretSharing;
using SecretSharingDotNet.Math;

namespace BackupPlatform.Encryption;

public sealed class BpeShareException(string message) : Exception(message);

public static class RecoveryShares
{
    public const string TextPrefix = "BPSHARE2:";
    public const string LegacyTextPrefix = "BPSHARE1:";
    public const int MinShares = 2;

    private const char CoordinateSeparator = '-';

    public static IReadOnlyList<string> Split(ReadOnlySpan<byte> secret, int threshold, int total)
    {
        if (secret.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(nameof(secret), "The secret must not be empty.");
        }

        using var splitter = new SecretSplitter<BigInteger>();
        using var value = (Secret<BigInteger>)secret;
        using var shares = splitter.MakeShares(threshold, total, value);
        using var text = shares.ToCharArray(true, false, ShareFormat.Extended);

        return new string(text.PoolArray, 0, text.Length)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => TextPrefix + line)
            .ToArray();
    }

    public static byte[] Combine(IReadOnlyList<string> shares)
    {
        ArgumentNullException.ThrowIfNull(shares);
        if (shares.Count < MinShares)
        {
            throw new BpeShareException($"At least {MinShares} shares are required.");
        }

        var lines = shares.Select(ParseText).ToArray();
        var indexes = lines.Select(IndexOf).ToArray();
        if (indexes.Distinct().Count() != indexes.Length)
        {
            throw new BpeShareException("The same share was supplied more than once.");
        }

        try
        {
            using var pinned = lines.ToPinnedSecureShareLines();
            using var parsed = Shares<BigInteger>.FromTextLines(pinned);
            var gcd = new ExtendedEuclideanAlgorithm<BigInteger>();
            using var reconstructor = new SecretReconstructor<BigInteger>(gcd);
            using var secret = reconstructor.Reconstruction(parsed);
            using var bytes = secret.ToByteArray();
            return bytes.PoolArray.AsSpan(0, bytes.Length).ToArray();
        }
        catch (Exception exception) when (exception is SecretSharingException or InvalidShareException or ReconstructionException or FormatException or ArgumentException)
        {
            throw new BpeShareException("The shares could not be combined: at least one share is damaged, or the shares belong to different recovery kits.");
        }
    }

    private static string ParseText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.StartsWith(LegacyTextPrefix, StringComparison.Ordinal))
        {
            throw new BpeShareException("BPSHARE1 shares are no longer supported. Regenerate the recovery kit with this release.");
        }

        if (!trimmed.StartsWith(TextPrefix, StringComparison.Ordinal))
        {
            throw new BpeShareException($"Not a recovery share (missing {TextPrefix} prefix).");
        }

        var line = trimmed[TextPrefix.Length..];
        if (line.Count(character => character == CoordinateSeparator) != 2 || line.Any(character => character != CoordinateSeparator && !Uri.IsHexDigit(character)))
        {
            throw new BpeShareException("The recovery share text is not in the expected INDEX-VALUE-LEVEL format.");
        }

        return line;
    }

    private static int IndexOf(string line)
    {
        var index = int.Parse(line.AsSpan(0, line.IndexOf(CoordinateSeparator)), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (index < 1)
        {
            throw new BpeShareException("The recovery share has an invalid index.");
        }

        return index;
    }
}
