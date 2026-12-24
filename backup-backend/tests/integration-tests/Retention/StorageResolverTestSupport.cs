using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.IntegrationTests;

internal sealed class TestAreaCatalog : IStorageAreaCatalog
{
    public List<StorageAreaEntry> Items { get; } = [];
    public Dictionary<Guid, Guid> Bindings { get; } = [];
    public HashSet<Guid> Available { get; } = [];

    public IReadOnlyList<StorageAreaEntry> Areas => Items;
    public Task EnsureLoadedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds => Bindings;

    public bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area)
    {
        if (Bindings.TryGetValue(workspaceId, out var areaId) && Items.SingleOrDefault(item => item.Id == areaId) is { } found)
        {
            area = found;
            return true;
        }
        area = null!;
        return false;
    }

    public bool IsAvailable(Guid areaId) => Available.Contains(areaId);

    public int WorkspaceCount(Guid areaId) => Bindings.Values.Count(id => id == areaId);

    public StorageAreaEntry Add(string root, Guid workspace, bool available = true, bool mountCheckRequired = false, string? mountSource = null)
    {
        var now = DateTimeOffset.UtcNow;
        var area = new StorageAreaEntry(Guid.NewGuid(), "Area " + Guid.NewGuid().ToString("N"), root, "device:1", null, true,
            mountCheckRequired, mountSource, now, now);
        Items.Add(area);
        Bindings[workspace] = area.Id;
        if (available) Available.Add(area.Id);
        return area;
    }
}

internal static class TestStorageResolverFactory
{
    public static ConfiguredBackupStorageResolver Build(BackupStorageOptions options, TestAreaCatalog? catalog = null)
    {
        catalog ??= new TestAreaCatalog();
        return new ConfiguredBackupStorageResolver(options, new StorageAreaWorkspaceResolver(catalog, options), catalog);
    }
}

internal static class StorageAreaFixture
{
    public static async Task<Guid> BindAsync(PostgreSqlFixture fixture, Guid workspaceId, string root, bool mountCheckRequired = false, string? mountSource = null)
    {
        await using var context = fixture.CreatePlatformContext();
        var now = DateTimeOffset.UtcNow;
        var area = new StorageArea(Guid.NewGuid(), "Area " + Guid.NewGuid().ToString("N"), root, "device:test", null, true,
            mountCheckRequired, mountSource, now);
        context.StorageAreas.Add(area);
        context.WorkspaceStorageBindings.Add(new WorkspaceStorageBinding(new BackupPlatform.Domain.Identity.TenantId(workspaceId), area.Id, now));
        await context.SaveChangesAsync();
        return area.Id;
    }
}
