using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.UnitTests.Storage;

public sealed class WorkspacePlacementServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bp-placement-" + Guid.NewGuid().ToString("N"));

    public WorkspacePlacementServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Area(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static StorageAreaEntry Entry(string name, string root, bool enabled = true, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), name, root, "device:1", null, enabled, false, null, Now, Now);

    private static WorkspacePlacementService Service(FakeCatalog catalog, long total = 100, long free = 100) =>
        new(catalog, new CentralStorageCapacityClient(
            new BackupStorageOptions(),
            queryCapacity: _ => (total, total - free, free),
            volumeIdentity: root => root));

    [Fact]
    public async Task No_area_is_reported_as_no_area()
    {
        var result = await Service(new FakeCatalog()).PlaceAsync(CancellationToken.None);

        Assert.Equal(WorkspacePlacementOutcome.NoArea, result.Outcome);
    }

    [Fact]
    public async Task Every_area_disabled_is_reported_as_disabled()
    {
        var catalog = new FakeCatalog();
        catalog.Areas.Add(Entry("Off", Area("off"), enabled: false));

        var result = await Service(catalog).PlaceAsync(CancellationToken.None);

        Assert.Equal(WorkspacePlacementOutcome.AreaDisabled, result.Outcome);
    }

    [Fact]
    public async Task The_enabled_area_with_the_most_allocatable_space_is_chosen()
    {
        var catalog = new FakeCatalog();
        catalog.Areas.Add(Entry("Small", Area("small")));
        var large = Entry("Large", Area("large"));
        catalog.Areas.Add(large);
        catalog.Areas.Add(Entry("Off", Area("off"), enabled: false));
        var capacities = new Dictionary<string, long>
        {
            [catalog.Areas[0].RootDirectory] = 10,
            [large.RootDirectory] = 90,
            [catalog.Areas[2].RootDirectory] = 500
        };
        var service = new WorkspacePlacementService(catalog, new CentralStorageCapacityClient(
            new BackupStorageOptions(),
            queryCapacity: root => (100, 100 - capacities[root], capacities[root]),
            volumeIdentity: root => root));

        var result = await service.PlaceAsync(CancellationToken.None);

        Assert.Equal(WorkspacePlacementOutcome.Placed, result.Outcome);
        Assert.Equal(large.Id, result.AreaId);
    }

    [Fact]
    public async Task Equal_space_is_broken_by_name_then_identifier()
    {
        var shared = Area("shared");
        var beta = Entry("Beta", shared, id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var zeta = Entry("Zeta", shared, id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var catalog = new FakeCatalog();
        catalog.Areas.Add(zeta);
        catalog.Areas.Add(beta);

        var result = await Service(catalog).PlaceAsync(CancellationToken.None);

        Assert.Equal(beta.Id, result.AreaId);

        catalog.Areas.Clear();
        catalog.Areas.Add(Entry("Same", shared, id: Guid.Parse("00000000-0000-0000-0000-000000000009")));
        catalog.Areas.Add(Entry("Same", shared, id: Guid.Parse("00000000-0000-0000-0000-000000000003")));

        Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000003"), (await Service(catalog).PlaceAsync(CancellationToken.None)).AreaId);
    }

    [Fact]
    public async Task A_missing_or_full_area_is_skipped()
    {
        var catalog = new FakeCatalog();
        catalog.Areas.Add(Entry("Missing", Path.Combine(_root, "missing")));
        catalog.Areas.Add(Entry("Full", Area("full")));
        var usable = Entry("Usable", Area("usable"));
        catalog.Areas.Add(usable);
        var free = new Dictionary<string, long> { [catalog.Areas[1].RootDirectory] = 0, [usable.RootDirectory] = 20 };
        var service = new WorkspacePlacementService(catalog, new CentralStorageCapacityClient(
            new BackupStorageOptions(),
            queryCapacity: root => (100, 100 - free[root], free[root]),
            volumeIdentity: root => root));

        var result = await service.PlaceAsync(CancellationToken.None);

        Assert.Equal(usable.Id, result.AreaId);
    }

    private sealed class FakeCatalog : IStorageAreaCatalog
    {
        public List<StorageAreaEntry> Areas { get; } = [];
        IReadOnlyList<StorageAreaEntry> IStorageAreaCatalog.Areas => Areas;
        public Task EnsureLoadedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds => new Dictionary<Guid, Guid>();
        public bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area) { area = null!; return false; }
        public bool IsAvailable(Guid areaId) => true;
        public int WorkspaceCount(Guid areaId) => 0;
    }
}
