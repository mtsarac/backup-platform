using System.Collections.Concurrent;
using BackupPlatform.Api.Backups;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Storage;

public sealed class StorageAreaWorkspaceResolver(IStorageAreaCatalog catalog, BackupStorageOptions options, IWorkspaceOperationGate? gate = null) : IWorkspaceStorageResolver
{
    private readonly ConcurrentDictionary<Guid, AreaProviders> _providers = new();

    public IStorageProvider? Resolve(TenantId workspaceId)
    {
        ArgumentNullException.ThrowIfNull(workspaceId);
        if (gate?.IsFenced(workspaceId.Value) == true) return null;
        if (options.Central?.ScopeFor(workspaceId.Value) is not { } scope) return null;
        if (!catalog.TryGetAreaForWorkspace(workspaceId.Value, out var area)) return null;
        return ProviderFor(area, scope);
    }

    private IStorageProvider ProviderFor(StorageAreaEntry area, string scope)
    {
        var available = catalog.IsAvailable(area.Id);
        while (true)
        {
            var current = _providers.GetOrAdd(area.Id,
                _ => new AreaProviders(area.RootDirectory, available, area.MountCheckRequired, area.MountSource));
            if (current.Matches(area.RootDirectory, available, area.MountCheckRequired, area.MountSource)) return current.For(scope);
            var replacement = new AreaProviders(area.RootDirectory, available, area.MountCheckRequired, area.MountSource);
            if (_providers.TryUpdate(area.Id, replacement, current)) return replacement.For(scope);
        }
    }

    private sealed class AreaProviders(string rootDirectory, bool available, bool mountCheckRequired, string? mountSource)
    {
        private readonly ConcurrentDictionary<string, IStorageProvider> _byScope = new(StringComparer.Ordinal);
        private readonly CentralMountGuard? _guard =
            mountCheckRequired ? new CentralMountGuard(rootDirectory, expectedSource: mountSource) : null;

        public bool Matches(string root, bool isAvailable, bool requiresMount, string? source) =>
            rootDirectory == root && available == isAvailable && mountCheckRequired == requiresMount && mountSource == source;

        public IStorageProvider For(string scope) =>
            _byScope.GetOrAdd(scope, value => new CentralStorageProvider(new CentralStorageOptions(rootDirectory, value, _guard)));
    }
}
