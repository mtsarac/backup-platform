using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.StorageProviders.Central;

public sealed record CentralStorageOptions
{
    public CentralStorageOptions(string rootDirectory, string tenantScope, CentralMountGuard? mountGuard = null)
    {
        RootDirectory = FileSystemStorageRoot.Normalize(rootDirectory);
        ArgumentNullException.ThrowIfNull(tenantScope);
        if (tenantScope.Contains('/'))
        {
            throw new ArgumentException("The tenant scope must be a single storage key segment.", nameof(tenantScope));
        }

        if (tenantScope.Any(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException("The tenant scope must be lowercase so scopes stay distinct on case-insensitive file systems.", nameof(tenantScope));
        }

        TenantScope = new StorageObjectKey(tenantScope).Value;
        MountGuard = mountGuard;
    }

    public string RootDirectory { get; }

    public string TenantScope { get; }

    public CentralMountGuard? MountGuard { get; }
}

public sealed class CentralStorageProvider : FileSystemStorageProvider
{
    public const string TenantsDirectory = "tenants";

    public CentralStorageOptions Options { get; }

    public CentralStorageProvider(CentralStorageOptions options)
        : base(
            StorageProviderId.Central,
            StorageTopology.AgentDirect,
            (options ?? throw new ArgumentNullException(nameof(options))).RootDirectory,
            [TenantsDirectory, options.TenantScope],
            options.MountGuard is { } guard ? guard.EnsureMounted : null,
            options.MountGuard is { } writeGuard ? writeGuard.BeginWrite : null)
    {
        Options = options;
    }
}
