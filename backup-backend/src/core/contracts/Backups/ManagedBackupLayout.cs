using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BackupPlatform.Contracts.Backups;

public sealed record ManagedStorageKey(string Prefix, Guid TenantId, Guid JobId, Guid RunId, Guid AttemptId, string FileName, bool IsPartial);

public static class ManagedBackupLayout
{
    private const int MaxDatabaseNameLength = 48;
    private const string ArtifactPattern = @"[A-Za-z0-9_\-]{1,48}_[0-9]{8}T[0-9]{6}Z_[0-9a-f]{8}_FULL\.bak(?:\.bpe)?";
    private const string RepairPattern = @"repair_[0-9a-f]{32}_[0-9a-f]{32}_FULL\.bak";

    private static readonly Regex ArtifactName = new($@"^(?:{ArtifactPattern}|{RepairPattern})\z", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PartialName = new($@"^\.(?:{ArtifactPattern}|{RepairPattern})(?:\.[0-9a-f]{{32}})?\.partial\z", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static string StagedFileName(string databaseName, DateTimeOffset startedAt, Guid unique)
    {
        ArgumentNullException.ThrowIfNull(databaseName);
        var safe = new StringBuilder(Math.Min(databaseName.Length, MaxDatabaseNameLength));
        foreach (var character in databaseName)
        {
            if (safe.Length == MaxDatabaseNameLength)
            {
                break;
            }

            safe.Append(character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' ? character : '_');
        }

        if (safe.Length == 0)
        {
            safe.Append("database");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{safe}_{startedAt.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}_{unique.ToString("N", CultureInfo.InvariantCulture)[..8]}_FULL.bak");
    }

    public static string AttemptScope(Guid tenantId, Guid jobId, Guid runId, Guid attemptId) =>
        string.Create(CultureInfo.InvariantCulture, $"{tenantId:N}/{jobId:N}/{runId:N}/{attemptId:N}");

    public static string RepairFileName(Guid operationId, Guid leaseToken) =>
        string.Create(CultureInfo.InvariantCulture, $"repair_{operationId:N}_{leaseToken:N}_FULL.bak");

    public static bool IsManagedArtifactName(string? fileName) => fileName is not null && fileName.Length <= 128 && ArtifactName.IsMatch(fileName);

    public static bool IsManagedPartialName(string? fileName) => fileName is not null && fileName.Length <= 192 && PartialName.IsMatch(fileName);

    public static bool IsPartialSibling(string? targetKey, string? candidateKey)
    {
        if (string.IsNullOrEmpty(targetKey) || string.IsNullOrEmpty(candidateKey)) return false;
        var targetSlash = targetKey.LastIndexOf('/');
        var candidateSlash = candidateKey.LastIndexOf('/');
        var targetScope = targetSlash >= 0 ? targetKey[..targetSlash] : "";
        var candidateScope = candidateSlash >= 0 ? candidateKey[..candidateSlash] : "";
        if (!string.Equals(targetScope, candidateScope, StringComparison.Ordinal)) return false;
        var targetName = targetSlash >= 0 ? targetKey[(targetSlash + 1)..] : targetKey;
        var candidateName = candidateSlash >= 0 ? candidateKey[(candidateSlash + 1)..] : candidateKey;
        return candidateName.StartsWith($".{targetName}", StringComparison.Ordinal) && candidateName.EndsWith(".partial", StringComparison.Ordinal);
    }

    public static bool TryParseStorageKey(string? key, out ManagedStorageKey? parsed)
    {
        parsed = null;
        if (string.IsNullOrEmpty(key) || key.Length > 1024)
        {
            return false;
        }

        var segments = key.Split('/');
        if (segments.Length < 5)
        {
            return false;
        }

        var fileName = segments[^1];
        var partial = IsManagedPartialName(fileName);
        if (!partial && !IsManagedArtifactName(fileName))
        {
            return false;
        }

        Span<Guid> ids = stackalloc Guid[4];
        for (var index = 0; index < 4; index++)
        {
            var text = segments[segments.Length - 5 + index];
            if (text.Length != 32 || text.Any(character => !(character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                || !Guid.TryParseExact(text, "N", out ids[index]) || ids[index] == Guid.Empty)
            {
                return false;
            }
        }

        parsed = new ManagedStorageKey(string.Join('/', segments.Take(segments.Length - 5)), ids[0], ids[1], ids[2], ids[3], fileName, partial);
        return true;
    }
}
