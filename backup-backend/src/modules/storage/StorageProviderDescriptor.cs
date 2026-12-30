using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.Storage;

public enum StorageProviderAvailability
{
    Available = 1,
    Planned = 2
}

public enum StorageTestMode
{
    None = 0,
    BackendRoundTrip = 1,
    AgentSide = 2,
    BackendReadAccess = 3
}

public enum StorageFieldKind
{
    Text = 1,
    Number = 2,
    Boolean = 3
}

public sealed record StorageFieldDefinition(string Name, string Label, StorageFieldKind Kind, bool Required, int MaxLength = 128);

public sealed record StorageSecretFieldDefinition(string Name, string Label, bool Required);

public sealed record StorageProviderDescriptor
{
    public StorageProviderDescriptor(
        string providerType, string displayName, StorageProviderAvailability availability, StorageTopology? topology,
        BackupStorageExecutionLocation? executionLocation, IEnumerable<string> capabilities, IEnumerable<StorageOwnership> supportedOwnerships,
        bool tenantCreatable, bool platformCreatable, int? maxConnectionsPerTenant, IEnumerable<StorageFieldDefinition> configFields,
        IEnumerable<StorageSecretFieldDefinition> secretFields, StorageTestMode testMode)
    {
        if (!StorageProviderTypes.IsValid(providerType)) throw new ArgumentException("Invalid provider type.", nameof(providerType));
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ProviderType = providerType;
        DisplayName = displayName;
        Availability = availability;
        Topology = topology;
        ExecutionLocation = executionLocation;
        Capabilities = [.. capabilities.Order(StringComparer.Ordinal)];
        SupportedOwnerships = [.. supportedOwnerships.Distinct()];
        TenantCreatable = tenantCreatable && availability == StorageProviderAvailability.Available;
        PlatformCreatable = platformCreatable && availability == StorageProviderAvailability.Available;
        MaxConnectionsPerTenant = maxConnectionsPerTenant is { } max && max < 1 ? throw new ArgumentOutOfRangeException(nameof(maxConnectionsPerTenant)) : maxConnectionsPerTenant;
        ConfigFields = [.. configFields, new("site", "Physical site / failure domain", StorageFieldKind.Text, false, 64),
            new("mediaClass", "Media class (disk, object-storage, tape)", StorageFieldKind.Text, false, 32)];
        SecretFields = [.. secretFields];
        TestMode = availability == StorageProviderAvailability.Available ? testMode : StorageTestMode.None;
        var names = ConfigFields.Select(field => field.Name).Concat(SecretFields.Select(field => field.Name)).ToList();
        if (names.Any(name => !StorageConnection.IsFieldName(name)) || names.Distinct(StringComparer.Ordinal).Count() != names.Count)
        {
            throw new ArgumentException("Field names must be valid and unique across configuration and secret fields.", nameof(configFields));
        }
        if (SupportedOwnerships.Count == 0) throw new ArgumentException("At least one ownership is required.", nameof(supportedOwnerships));
    }

    public string ProviderType { get; }
    public string DisplayName { get; }
    public StorageProviderAvailability Availability { get; }
    public StorageTopology? Topology { get; }
    public BackupStorageExecutionLocation? ExecutionLocation { get; }
    public IReadOnlyList<string> Capabilities { get; }
    public IReadOnlyList<StorageOwnership> SupportedOwnerships { get; }
    public bool TenantCreatable { get; }
    public bool PlatformCreatable { get; }
    public int? MaxConnectionsPerTenant { get; }
    public IReadOnlyList<StorageFieldDefinition> ConfigFields { get; }
    public IReadOnlyList<StorageSecretFieldDefinition> SecretFields { get; }
    public StorageTestMode TestMode { get; }

    public bool IsAvailable => Availability == StorageProviderAvailability.Available;

    public StorageOwnership DefaultOwnership => SupportedOwnerships[0];

    public static IReadOnlyList<string> CapabilityNames(StorageCapabilities capabilities) => [.. capabilities.Select(capability => capability.Value)];
}

public static class BuiltInStorageProviders
{
    public static StorageProviderDescriptor Local { get; } = new(
        StorageProviderTypes.Local, "Local (Agent diski)", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Agent,
        StorageProviderDescriptor.CapabilityNames(FileSystemStorageProvider.FileSystemCapabilities), [StorageOwnership.TenantManaged],
        tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
        [new("agentId", "Bilgisayar", StorageFieldKind.Text, false, 36), new("volume", "Klasör", StorageFieldKind.Text, true, 512)], [], StorageTestMode.AgentSide);

    public static StorageProviderDescriptor Central { get; } = new(
        StorageProviderTypes.Central, "Managed Storage (Central)", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Backend,
        StorageProviderDescriptor.CapabilityNames(FileSystemStorageProvider.FileSystemCapabilities), [StorageOwnership.PlatformManaged],
        tenantCreatable: false, platformCreatable: true, maxConnectionsPerTenant: 1, [], [], StorageTestMode.BackendRoundTrip);

    public static StorageProviderDescriptor Sftp { get; } = new(
        StorageProviderTypes.Sftp, "SFTP", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Backend,
        ["storage.read", "storage.delete", "storage.atomic-publish", "storage.resume", "storage.verify-absence"], [StorageOwnership.TenantManaged],
        tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
        [
            new("host", "Host", StorageFieldKind.Text, true, 253),
            new("port", "Port", StorageFieldKind.Number, false, 5),
            new("username", "Username", StorageFieldKind.Text, true, 128),
            new("authenticationType", "Authentication type", StorageFieldKind.Text, true, 16),
            new("remoteBaseDirectory", "Remote base directory", StorageFieldKind.Text, false, 512),
            new("hostKeyFingerprint", "SSH host key fingerprint (SHA256)", StorageFieldKind.Text, true, 64)
        ],
        [new("password", "Password", false), new("privateKey", "SSH private key", false), new("passphrase", "Private key passphrase", false)],
        StorageTestMode.AgentSide);

    public static StorageProviderDescriptor GoogleDrive { get; } = new(
        StorageProviderTypes.GoogleDrive, "Google Drive", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Backend,
        ["storage.read", "storage.delete", "storage.atomic-publish", "storage.resume", "storage.verify-absence"], [StorageOwnership.TenantManaged],
        tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
        [
            new("accountEmail", "Google hesabı", StorageFieldKind.Text, false, 256),
            new("accountName", "Hesap adı", StorageFieldKind.Text, false, 256),
            new("folderId", "Klasör ID", StorageFieldKind.Text, false, 128)
        ],
        [new("refreshToken", "Refresh token", false)],
        StorageTestMode.AgentSide);

    public static StorageProviderDescriptor S3 { get; } = new(
        StorageProviderTypes.S3, "S3-compatible object storage", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Backend,
        ["storage.read", "storage.delete", "storage.atomic-publish", "storage.multipart", "storage.resume", "storage.verify-absence"], [StorageOwnership.TenantManaged],
        tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
        [new("endpoint", "HTTPS endpoint", StorageFieldKind.Text, true, 512), new("bucket", "Bucket", StorageFieldKind.Text, true, 63),
            new("region", "Signing region", StorageFieldKind.Text, true, 64),
            new("objectLockMode", "Object Lock (COMPLIANCE or GOVERNANCE)", StorageFieldKind.Text, false, 16),
            new("retentionDays", "WORM retention days", StorageFieldKind.Number, false, 5)],
        [new("accessKey", "Access key", true), new("secretKey", "Secret key", true), new("sessionToken", "Session token", false)],
        StorageTestMode.BackendReadAccess);

    public static StorageProviderDescriptor Smb { get; } = new(
        StorageProviderTypes.Smb, "SMB / NAS", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Backend,
        ["storage.read", "storage.delete", "storage.atomic-publish", "storage.verify-absence"], [StorageOwnership.TenantManaged],
        tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
        [new("host", "NAS host", StorageFieldKind.Text, true, 253), new("share", "Share name", StorageFieldKind.Text, true, 80),
            new("folder", "Folder", StorageFieldKind.Text, false, 512), new("username", "Username", StorageFieldKind.Text, true, 128)],
        [new("password", "Password", true), new("domain", "Domain", false)], StorageTestMode.AgentSide);

    public static StorageProviderDescriptor Ftp { get; } = new(
        StorageProviderTypes.Ftp, "FTP / FTPS", StorageProviderAvailability.Available, StorageTopology.AgentDirect, BackupStorageExecutionLocation.Backend,
        ["storage.read", "storage.delete", "storage.atomic-publish", "storage.verify-absence"], [StorageOwnership.TenantManaged],
        tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
        [
            new("host", "Host", StorageFieldKind.Text, true, 253),
            new("port", "Port", StorageFieldKind.Number, false, 5),
            new("username", "Username", StorageFieldKind.Text, true, 128),
            new("folder", "Folder", StorageFieldKind.Text, false, 512),
            new("encryption", "Encryption (FTPS or none)", StorageFieldKind.Text, true, 16),
            new("certificateFingerprint", "Certificate fingerprint (SHA256)", StorageFieldKind.Text, false, 64)
        ],
        [new("password", "Password", true)], StorageTestMode.AgentSide);

    public static IReadOnlyList<StorageProviderDescriptor> All { get; } = [Local, Central, Sftp, GoogleDrive, S3, Smb, Ftp];
}


public interface IStorageProviderCatalog
{
    IReadOnlyList<StorageProviderDescriptor> Descriptors { get; }

    StorageProviderDescriptor? Find(string providerType);
}

public sealed class StorageProviderCatalog : IStorageProviderCatalog
{
    private readonly Dictionary<string, StorageProviderDescriptor> _byType;

    public StorageProviderCatalog(IEnumerable<StorageProviderDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var list = descriptors.ToList();
        _byType = list.ToDictionary(descriptor => descriptor.ProviderType, StringComparer.Ordinal);
        Descriptors = [.. list.OrderBy(descriptor => descriptor.Availability).ThenBy(descriptor => descriptor.DisplayName, StringComparer.Ordinal)];
    }

    public static StorageProviderCatalog BuiltIn() => new(BuiltInStorageProviders.All);

    public IReadOnlyList<StorageProviderDescriptor> Descriptors { get; }

    public StorageProviderDescriptor? Find(string providerType) => _byType.GetValueOrDefault(providerType);
}
