using BackupPlatform.Api.Storage;
using Microsoft.Extensions.DependencyInjection;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.SecretProviders.Abstractions;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.StorageProviders.Local;

namespace BackupPlatform.Api.Backups;

public sealed class ConfiguredBackupStorageResolver : IBackupStorageResolver
{
    private const string DefaultTarget = "default";

    private readonly IStorageProvider? _local;
    private readonly IReadOnlyList<BackupManagedStorage> _managed;
    private readonly IWorkspaceStorageResolver _workspaces;
    private readonly IStorageAreaCatalog _catalog;
    private readonly IServiceScopeFactory? _scopes;
    private readonly SftpConnectionProviderFactory? _sftp;
    private readonly GoogleDriveConnectionProviderFactory? _googleDrive;
    private readonly NetworkStorageConnectionProviderFactory? _network;

    public ConfiguredBackupStorageResolver(BackupStorageOptions options, IWorkspaceStorageResolver workspaces, IStorageAreaCatalog catalog,
        IServiceScopeFactory? scopes = null, SftpConnectionProviderFactory? sftp = null,
        GoogleDriveConnectionProviderFactory? googleDrive = null, NetworkStorageConnectionProviderFactory? network = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(catalog);
        options.ThrowIfInvalid();
        _workspaces = workspaces;
        _catalog = catalog;
        _scopes = scopes;
        _sftp = sftp;
        _googleDrive = googleDrive;
        _network = network;
        var managed = new List<BackupManagedStorage>();
        if (options.Local?.RootDirectory is { } localRoot && !string.IsNullOrWhiteSpace(localRoot))
        {
            _local = new LocalStorageProvider(new LocalStorageOptions(localRoot));
            managed.Add(new BackupManagedStorage("local", StorageProviderId.Local, null, _local));
        }
        _managed = managed;
    }

    public IReadOnlyList<BackupManagedStorage> ManagedStorages => [.. _managed, .. CentralStorages()];

    private IEnumerable<BackupManagedStorage> CentralStorages()
    {
        foreach (var workspace in _catalog.WorkspaceAreaIds.Keys.Order())
        {
            var tenant = new TenantId(workspace);
            if (_workspaces.Resolve(tenant) is not { } provider) continue;
            yield return new BackupManagedStorage($"central:{workspace:N}", StorageProviderId.Central, tenant, provider);
        }
    }

    public IStorageProvider? Resolve(TenantId tenantId, string storageProvider, string storageTarget)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        if (storageProvider is StorageProviderTypes.S3 or StorageProviderTypes.Smb)
            return _scopes is not null && _network is not null && Guid.TryParse(storageTarget, out var networkId) && networkId != Guid.Empty
                ? new ScopedNetworkProvider(tenantId, networkId, storageProvider, _scopes, _network) : null;
        if (storageProvider == StorageProviderTypes.Sftp)
        {
            return _scopes is not null && _sftp is not null && Guid.TryParse(storageTarget, out var connectionId) && connectionId != Guid.Empty
                ? new ScopedSftpProvider(tenantId, connectionId, _scopes, _sftp)
                : null;
        }
        if (storageProvider == StorageProviderTypes.GoogleDrive)
        {
            return _scopes is not null && _googleDrive is not null && Guid.TryParse(storageTarget, out var connectionId) && connectionId != Guid.Empty
                ? new ScopedGoogleDriveProvider(tenantId, connectionId, _scopes, _googleDrive)
                : null;
        }
        if (storageTarget != storageProvider && storageTarget != DefaultTarget) return null;
        return storageProvider switch
        {
            "local" => _local,
            "central" => _workspaces.Resolve(tenantId),
            _ => null
        };
    }

    private sealed class ScopedSftpProvider(
        TenantId tenantId, Guid connectionId, IServiceScopeFactory scopes, SftpConnectionProviderFactory factory) : IStorageProvider
    {
        private static readonly StorageCapabilities Supported = new([
            StorageCapabilityIds.Read, StorageCapabilityIds.Delete, StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.VerifyAbsence]);

        public StorageProviderId Id { get; } = new(StorageProviderTypes.Sftp);
        public StorageTopology Topology => StorageTopology.BackendRelayed;
        public StorageCapabilities Capabilities => Supported;

        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.PutAsync(key, content, options, progress, token), cancellationToken);

        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.ExistsAsync(key, token), cancellationToken);

        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.GetMetadataAsync(key, token), cancellationToken);

        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.VerifyAsync(key, expected, token), cancellationToken);

        public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.OpenReadAsync(key, token), cancellationToken);

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) =>
            ExecuteAsync(async (provider, cancellation) =>
            {
                await provider.AbortTransferAsync(key, providerState, cancellation);
                return true;
            }, cancellationToken);

        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.DeleteAsync(key, token), cancellationToken);
        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "SFTP enumeration is not supported.");

        private async Task<T> ExecuteAsync<T>(Func<IStorageProvider, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IStorageConnectionPlatformStore>();
            var record = await store.FindAsync(connectionId, tenantId, cancellationToken);
            if (record is null || record.Connection.Id != connectionId || record.Connection.TenantId != tenantId
                || record.Connection.ProviderType != StorageProviderTypes.Sftp)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The SFTP storage connection is not available.");
            var secrets = scope.ServiceProvider.GetRequiredService<ISecretProvider>();
            var provider = factory.Create(record.Connection, secrets);
            try
            {
                return await operation(provider, cancellationToken);
            }
            catch (SecretUndecryptableException)
            {
                await StorageSecretReauthorizationMarker.MarkAsync(
                    scope.ServiceProvider.GetRequiredService<DbContextOptions<PlatformDbContext>>(), record.Connection);
                throw StorageSecretReauthorizationMarker.Undecryptable();
            }
        }
    }

    private sealed class ScopedGoogleDriveProvider(
        TenantId tenantId, Guid connectionId, IServiceScopeFactory scopes, GoogleDriveConnectionProviderFactory factory) : IStorageProvider
    {
        private static readonly StorageCapabilities Supported = new([
            StorageCapabilityIds.Read, StorageCapabilityIds.Delete, StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.VerifyAbsence]);

        public StorageProviderId Id { get; } = new(StorageProviderTypes.GoogleDrive);
        public StorageTopology Topology => StorageTopology.BackendRelayed;
        public StorageCapabilities Capabilities => Supported;

        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.PutAsync(key, content, options, progress, token), cancellationToken);

        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.ExistsAsync(key, token), cancellationToken);

        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.GetMetadataAsync(key, token), cancellationToken);

        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.VerifyAsync(key, expected, token), cancellationToken);

        public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.OpenReadAsync(key, token), cancellationToken);

        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken cancellationToken) =>
            ExecuteAsync(async (provider, cancellation) =>
            {
                await provider.AbortTransferAsync(key, providerState, cancellation);
                return true;
            }, cancellationToken);

        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken cancellationToken) =>
            ExecuteAsync((provider, token) => provider.DeleteAsync(key, token), cancellationToken);

        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken cancellationToken) =>
            throw new StorageException(StorageFailureKind.NotSupported, "Google Drive enumeration is not supported.");

        private async Task<T> ExecuteAsync<T>(Func<IStorageProvider, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IStorageConnectionPlatformStore>();
            var record = await store.FindAsync(connectionId, tenantId, cancellationToken);
            if (record is null || record.Connection.Id != connectionId || record.Connection.TenantId != tenantId
                || record.Connection.ProviderType != StorageProviderTypes.GoogleDrive)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The Google Drive storage connection is not available.");
            var secrets = scope.ServiceProvider.GetRequiredService<ISecretProvider>();
            var provider = factory.Create(record.Connection, secrets);
            return await operation(provider, cancellationToken);
        }
    }

    private sealed class ScopedNetworkProvider(TenantId tenantId, Guid connectionId, string providerType,
        IServiceScopeFactory scopes, NetworkStorageConnectionProviderFactory factory) : IStorageProvider
    {
        public StorageProviderId Id { get; } = new(providerType);
        public StorageTopology Topology => StorageTopology.AgentDirect;
        public StorageCapabilities Capabilities { get; } = new([StorageCapabilityIds.Read, StorageCapabilityIds.Delete,
            StorageCapabilityIds.AtomicPublish, StorageCapabilityIds.VerifyAbsence]);
        public Task<StorageObjectMetadata> PutAsync(StorageObjectKey key, Stream content, StoragePutOptions options, IProgress<long>? progress, CancellationToken token) =>
            ExecuteAsync((provider, cancellation) => provider.PutAsync(key, content, options, progress, cancellation), token);
        public Task<bool> ExistsAsync(StorageObjectKey key, CancellationToken token) => ExecuteAsync((provider, cancellation) => provider.ExistsAsync(key, cancellation), token);
        public Task<StorageObjectMetadata?> GetMetadataAsync(StorageObjectKey key, CancellationToken token) => ExecuteAsync((provider, cancellation) => provider.GetMetadataAsync(key, cancellation), token);
        public Task<StorageVerificationResult> VerifyAsync(StorageObjectKey key, StorageVerificationExpectation expected, CancellationToken token) =>
            ExecuteAsync((provider, cancellation) => provider.VerifyAsync(key, expected, cancellation), token);
        public Task<Stream> OpenReadAsync(StorageObjectKey key, CancellationToken token) => ExecuteAsync((provider, cancellation) => provider.OpenReadAsync(key, cancellation), token);
        public Task AbortTransferAsync(StorageObjectKey key, string providerState, CancellationToken token) =>
            ExecuteAsync(async (provider, cancellation) =>
            {
                await provider.AbortTransferAsync(key, providerState, cancellation);
                return true;
            }, token);
        public Task<bool> DeleteAsync(StorageObjectKey key, CancellationToken token) => ExecuteAsync((provider, cancellation) => provider.DeleteAsync(key, cancellation), token);
        public IAsyncEnumerable<StorageEntry> EnumerateAsync(StorageObjectKey? prefix, DateTimeOffset modifiedBefore, CancellationToken token) =>
            throw new StorageException(StorageFailureKind.NotSupported, "Connection storage cannot be enumerated.");
        private async Task<T> ExecuteAsync<T>(Func<IStorageProvider, CancellationToken, Task<T>> operation, CancellationToken token)
        {
            await using var scope = scopes.CreateAsyncScope();
            var record = await scope.ServiceProvider.GetRequiredService<IStorageConnectionPlatformStore>().FindAsync(connectionId, tenantId, token);
            if (record?.Connection is not { } connection || connection.TenantId != tenantId || connection.ProviderType != providerType)
                throw new StorageException(StorageFailureKind.InvalidConfiguration, "The storage connection is unavailable.");
            var provider = factory.Create(connection, scope.ServiceProvider.GetRequiredService<ISecretProvider>());
            try
            {
                return await operation(provider, token);
            }
            catch (SecretUndecryptableException)
            {
                await StorageSecretReauthorizationMarker.MarkAsync(
                    scope.ServiceProvider.GetRequiredService<DbContextOptions<PlatformDbContext>>(), connection);
                throw StorageSecretReauthorizationMarker.Undecryptable();
            }
        }
    }
}
