using System.Collections.Concurrent;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Storage;

public sealed class StorageAreaWorkspaceResolver(IStorageAreaCatalog catalog, BackupStorageOptions options) : IWorkspaceStorageResolver
{
    private readonly ConcurrentDictionary<Guid, AreaProviders> _providers = new();

    public IStorageProvider? Resolve(TenantId workspaceId)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        if (options.Central?.ScopeFor(workspaceId.Value) is not { } scope) return null;
        if (!catalog.TryGetAreaForWorkspace(workspaceId.Value, out var area)) return null;
        return ProviderFor(area, scope);
    }

    private IStorageProvider ProviderFor(StorageAreaEntry area, string scope)
    {
        var available = catalog.IsAvailable(area.Id);
        while (true)
        {
            var current = _providers.GetOrAdd(area.Id, _ => new AreaProviders(area.RootDirectory, available));
            if (current.Matches(area.RootDirectory, available)) return current.For(scope);
            var replacement = new AreaProviders(area.RootDirectory, available);
            if (_providers.TryUpdate(area.Id, replacement, current)) return replacement.For(scope);
        }
    }

    private sealed class AreaProviders(string rootDirectory, bool available)
    {
        private readonly ConcurrentDictionary<string, IStorageProvider> _byScope = new(StringComparer.Ordinal);

        public bool Matches(string root, bool isAvailable) => rootDirectory == root && available == isAvailable;

        public IStorageProvider For(string scope) =>
            _byScope.GetOrAdd(scope, value => new CentralStorageProvider(new CentralStorageOptions(rootDirectory, value)));
    }
}
