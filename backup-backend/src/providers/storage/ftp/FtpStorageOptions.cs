using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.StorageProviders.Ftp;

public static class FtpEncryptionModes
{
    public const string Ftps = "ftps";
    public const string None = "none";
}

public sealed record FtpCredential(string Password)
{
    public override string ToString() => "FtpCredential { [REDACTED] }";
}

public sealed class FtpNetworkOptions
{
    public static IReadOnlyList<string> AgentDefaultPrivateNetworks => OutboundAddressPolicy.DefaultPrivateNetworks;

    public string[] AllowedPrivateNetworks { get; init; }

    public FtpNetworkOptions(string[]? allowedPrivateNetworks = null)
    {
        AllowedPrivateNetworks = allowedPrivateNetworks ?? [];
    }
}

public sealed record FtpStorageOptions(string Host, int Port, string Username, string? Folder, string Encryption, string? CertificateFingerprint, Guid TenantId, Guid ConnectionId, IReadOnlyList<string>? ScopeSegments = null)
{
    public const string DefaultFolderName = "backup-platform";

    public FtpStorageOptions Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Host.Length > 253 || Uri.CheckHostName(Host) == UriHostNameType.Unknown || Host.Contains('%') || Host.EndsWith('.'))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP host is invalid.");
        if (Port is < 1 or > 65535)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP port is invalid.");
        if (string.IsNullOrWhiteSpace(Username) || Username.Length > 128 || Username.Any(char.IsControl) || HasLineBreak(Username))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP user name is invalid.");
        if (Encryption is not (FtpEncryptionModes.Ftps or FtpEncryptionModes.None))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP encryption mode is invalid.");
        if (TenantId == Guid.Empty || ConnectionId == Guid.Empty)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP connection identity is invalid.");
        if (!string.IsNullOrWhiteSpace(CertificateFingerprint))
        {
            try { StorageFingerprint.Validate(CertificateFingerprint); }
            catch (ArgumentException exception)
            {
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP certificate fingerprint is invalid.", exception);
            }
        }
        _ = NormalizeFolder(Folder);
        if (ScopeSegments?.Any(segment => !IsSafeSegment(segment)) == true)
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP storage scope is invalid.");
        return this;
    }

    public string EffectiveFolder => NormalizeFolder(Folder);

    public bool UsesDefaultFolder => string.IsNullOrWhiteSpace(Folder);

    public string[] Prefix => [.. EffectiveFolder.Split('/', StringSplitOptions.RemoveEmptyEntries), "tenants", TenantId.ToString("N"), "connections", ConnectionId.ToString("N")];

    public static string NormalizeFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/" + DefaultFolderName;
        if (path.Length > 512 || !path.StartsWith('/') || path.Any(char.IsControl) || HasLineBreak(path))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP folder must be an absolute path of at most 512 characters.");
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."))
            throw new StorageException(StorageFailureKind.InvalidConfiguration, "The FTP folder name is not valid.");
        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments);
    }

    public static bool IsSafeSegment(string segment) =>
        !string.IsNullOrEmpty(segment) && segment is not ("." or "..") && !segment.Any(char.IsControl) && !HasLineBreak(segment)
        && !segment.Contains('/') && !segment.Contains('\\');

    public static bool HasLineBreak(string? value) => value is not null && value.Any(character => character is '\r' or '\n' or '\0');
}
