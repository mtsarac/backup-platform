using System.Globalization;
using System.Numerics;
using SecretSharingDotNet.Cryptography;
using SecretSharingDotNet.Cryptography.SecureInput;
using SecretSharingDotNet.Cryptography.ShamirsSecretSharing;
using SecretSharingDotNet.Math;

namespace BackupPlatform.Encryption;

public sealed class BpeShareException : Exception
{
    public BpeShareException(string message)
        : base(message)
    {
    }

    public BpeShareException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class RecoveryShares
{
    public const string TextPrefix = "BPSHARE2:";
    public const string LegacyTextPrefix = "BPSHARE1:";
    public const int MinShares = 2;

    private const char CoordinateSeparator = '-';
    private const char HeaderSeparator = '/';
    private const char HeaderEnd = ':';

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
        var header = $"{TextPrefix}{threshold}{HeaderSeparator}{total}{HeaderEnd}";

        return new string(text.PoolArray, 0, text.Length)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => header + line)
            .ToArray();
    }

    public static byte[] Combine(IReadOnlyList<string> shares)
    {
        ArgumentNullException.ThrowIfNull(shares);
        if (shares.Count < MinShares)
        {
            throw new BpeShareException($"At least {MinShares} shares are required.");
        }

        var parsed = shares.Select(ParseText).ToArray();
        var first = parsed[0];
        if (parsed.Any(share => share.Threshold != first.Threshold || share.Total != first.Total))
        {
            throw new BpeShareException("The shares belong to different recovery kits.");
        }

        if (parsed.Select(share => share.Index).Distinct().Count() != parsed.Length)
        {
            throw new BpeShareException("The same share was supplied more than once.");
        }

        if (parsed.Length < first.Threshold)
        {
            throw new BpeShareException($"{first.Threshold} distinct shares are required but only {parsed.Length} were supplied.");
        }

        try
        {
            using var pinned = parsed.Select(share => share.Line).ToArray().ToPinnedSecureShareLines();
            using var values = Shares<BigInteger>.FromTextLines(pinned);
            var gcd = new ExtendedEuclideanAlgorithm<BigInteger>();
            using var reconstructor = new SecretReconstructor<BigInteger>(gcd);
            using var secret = reconstructor.Reconstruction(values);
            using var bytes = secret.ToByteArray();
            return bytes.PoolArray.AsSpan(0, bytes.Length).ToArray();
        }
        catch (Exception exception) when (exception is SecretSharingException or InvalidShareException or ReconstructionException or FormatException or ArgumentException)
        {
            throw new BpeShareException("The shares could not be combined: at least one share is damaged.", exception);
        }
    }

    private sealed record ParsedShare(string Index, int Threshold, int Total, string Line);

    private static ParsedShare ParseText(string text)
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

        var headerEnd = trimmed.IndexOf(HeaderEnd, TextPrefix.Length);
        if (headerEnd < 0)
        {
            throw new BpeShareException("The recovery share header is invalid.");
        }

        var header = trimmed[TextPrefix.Length..headerEnd].Split(HeaderSeparator);
        if (header.Length != 2 || !TryParse(header[0], out var threshold) || !TryParse(header[1], out var total) || threshold < MinShares || threshold > total)
        {
            throw new BpeShareException("The recovery share header is invalid.");
        }

        var line = trimmed[(headerEnd + 1)..];
        var firstSeparator = line.IndexOf(CoordinateSeparator);
        var lastSeparator = line.LastIndexOf(CoordinateSeparator);
        var index = firstSeparator > 0 ? line[..firstSeparator].TrimStart('0').ToUpperInvariant() : string.Empty;
        if (line.Count(character => character == CoordinateSeparator) != 2
            || index.Length == 0
            || lastSeparator <= firstSeparator
            || line.Any(character => character != CoordinateSeparator && !Uri.IsHexDigit(character)))
        {
            throw new BpeShareException("The recovery share text is not in the expected INDEX-VALUE-LEVEL format.");
        }

        return new ParsedShare(index, threshold, total, line);
    }

    private static bool TryParse(string value, out int result) =>
        int.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result);
}
