using System.Globalization;
using System.Net;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.Storage;

internal static class FtpConnectionRules
{
    public const string Ftps = "ftps";
    public const string None = "none";

    public static void ValidateConfiguration(Dictionary<string, string> values)
    {
        values.TryAdd("port", "21");
        var host = values["host"];
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('%') || host.EndsWith('.') || HasLineBreak(host))
            Invalid("host");
        if (!int.TryParse(values["port"], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            Invalid("port");
        var username = values["username"];
        if (username.Length is < 1 or > 128 || username.Any(char.IsControl) || HasLineBreak(username))
            Invalid("username");
        if (values["encryption"] is not (Ftps or None))
            Invalid("encryption");
        if (values.TryGetValue("folder", out var folder) && folder.Length > 0)
        {
            if (folder.Length > 512 || !folder.StartsWith('/') || folder.Any(char.IsControl) || folder.Contains("//", StringComparison.Ordinal)
                || folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment is "." or ".."))
                Invalid("folder");
            if (folder.Length > 1) values["folder"] = folder.TrimEnd('/');
        }
        if (values.TryGetValue("certificateFingerprint", out var fingerprint) && fingerprint.Length > 0)
        {
            if (values["encryption"] != Ftps) Invalid("certificateFingerprint");
            if (StorageFingerprint.TryCanonicalizeConnectionValue(fingerprint, out var canonical)) values["certificateFingerprint"] = canonical;
            else Invalid("certificateFingerprint");
        }
    }

    public static void ValidateSecret(IReadOnlyDictionary<string, string> configuration, IReadOnlyDictionary<string, string> values)
    {
        if (!values.TryGetValue("password", out var value) || string.IsNullOrEmpty(value))
            throw new InvalidStorageConnectionException("secret.password", "required");
        if (HasLineBreak(value))
            throw new InvalidStorageConnectionException("secret.password", "invalid_value");
    }

    private static bool HasLineBreak(string? value) => value is not null && value.Any(character => character is '\r' or '\n' or '\0');

    public static bool SameConfiguration(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && value == pair.Value);

    public static StorageConnection Candidate(StorageConnection source, IReadOnlyDictionary<string, string> configuration, string? secretReference = null,
        IReadOnlyList<string>? fieldNames = null)
    {
        var candidate = new StorageConnection(source.Id, source.TenantId, source.Name, source.ProviderType, source.Ownership,
            configuration, source.IsDefault, source.CreatedAt);
        if ((secretReference ?? source.SecretReference) is { } reference)
            candidate.AttachSecret(reference, fieldNames ?? source.SecretFieldNames, source.SecretUpdatedAt ?? source.CreatedAt);
        return candidate;
    }

    private static void Invalid(string field) => throw new InvalidStorageConnectionException($"configuration.{field}", "invalid_value");
}
