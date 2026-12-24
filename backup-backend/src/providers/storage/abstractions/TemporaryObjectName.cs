using System.Security.Cryptography;
using System.Text;

namespace BackupPlatform.StorageProviders.Abstractions;

public static class TemporaryObjectName
{
    private const int HexLength = 32;
    private const string Suffix = ".partial";

    public static string Unique(string finalName) => $".{Tag(finalName)}.{Guid.NewGuid():N}{Suffix}";

    public static string Fixed(string finalName) => $".{Tag(finalName)}{Suffix}";

    public static bool IsUniqueFor(string name, string finalName) =>
        name.Length == 2 + (2 * HexLength) + Suffix.Length && TryGetTag(name, out var tag) && tag == Tag(finalName);

    public static bool IsSibling(string? targetKey, string? candidateKey)
    {
        if (string.IsNullOrEmpty(targetKey) || string.IsNullOrEmpty(candidateKey)) return false;
        var targetName = targetKey.AsSpan(targetKey.LastIndexOf('/') + 1);
        var candidateName = candidateKey[(candidateKey.LastIndexOf('/') + 1)..];
        return targetKey.AsSpan(0, targetKey.Length - targetName.Length).SequenceEqual(candidateKey.AsSpan(0, candidateKey.Length - candidateName.Length))
            && TryGetTag(candidateName, out var tag) && tag == Tag(targetName);
    }

    public static bool TryGetTag(string name, out string? tag)
    {
        tag = null;
        var fixedLength = 1 + HexLength + Suffix.Length;
        if ((name.Length != fixedLength && name.Length != fixedLength + 1 + HexLength)
            || name[0] != '.' || !name.EndsWith(Suffix, StringComparison.Ordinal) || !IsHex(name.AsSpan(1, HexLength))
            || (name.Length != fixedLength && (name[1 + HexLength] != '.' || !IsHex(name.AsSpan(2 + HexLength, HexLength))))) return false;
        tag = name.Substring(1, HexLength);
        return true;
    }

    public static string Tag(ReadOnlySpan<char> finalName)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(finalName)];
        Encoding.UTF8.GetBytes(finalName, bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes).AsSpan(0, HexLength / 2));
    }

    private static bool IsHex(ReadOnlySpan<char> text) => text.IndexOfAnyExcept("0123456789abcdef") < 0;
}
