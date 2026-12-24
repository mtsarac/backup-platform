using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Health;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests.Health;

public sealed class StorageReadinessProbeTests
{
    private static StorageAreaEntry Area(string name, string root, bool enabled = true) =>
        new(Guid.NewGuid(), name, root, "device:test", null, enabled, false, null,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static CentralVolumeCapacityState Volume(
        CentralAreaRoot area,
        bool available,
        string status = StorageCapacityStatus.Available,
        string? reason = null,
        string? diagnostic = null) =>
        new("volume", false,
            [new CentralAreaCapacity(area.Id, area.RootDirectory, 100, 50, 50, 0, 50, status, available, reason, diagnostic)],
            100, 50, 50, 0, 50, status, true);

    private sealed class Catalog(params StorageAreaEntry[] areas) : IStorageAreaCatalog
    {
        private readonly List<StorageAreaEntry> _areas = [.. areas];
        public Func<CancellationToken, Task> Load { get; set; } = _ => Task.CompletedTask;
        public IReadOnlyList<StorageAreaEntry> Areas => _areas;
        public Task EnsureLoadedAsync(CancellationToken cancellationToken) => Load(cancellationToken);
        public void Add(StorageAreaEntry area) => _areas.Add(area);
        public IReadOnlyDictionary<Guid, Guid> WorkspaceAreaIds { get; } = new Dictionary<Guid, Guid>();
        public bool TryGetAreaForWorkspace(Guid workspaceId, out StorageAreaEntry area) { area = null!; return false; }
        public bool IsAvailable(Guid areaId) => true;
        public int WorkspaceCount(Guid areaId) => 0;
    }

    private static StorageReadinessProbe Probe(
        Func<IReadOnlyList<CentralAreaRoot>, IReadOnlyList<CentralVolumeCapacityState>> probe,
        TimeProvider time,
        params StorageAreaEntry[] areas) => new(new Catalog(areas), probe, time);

    private static StorageReadinessProbe ProbeWithLoad(
        Func<IReadOnlyList<CentralAreaRoot>, IReadOnlyList<CentralVolumeCapacityState>> probe,
        TimeProvider time,
        Func<CancellationToken, Task> load,
        params StorageAreaEntry[] areas) => new(new Catalog(areas) { Load = load }, probe, time);

    private static Func<IReadOnlyList<CentralAreaRoot>, IReadOnlyList<CentralVolumeCapacityState>> AllAvailable =>
        roots => roots.Select(root => Volume(root, available: true)).ToList();

    private static async Task AdvanceClockUntilAsync(FakeTimeProvider clock, Func<bool> done)
    {
        for (var attempt = 0; attempt < 2000 && !done(); attempt++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Zero_areas_is_ready_with_no_area_configured()
    {
        var result = await Probe(_ => throw new InvalidOperationException("No probe without an area."), new FakeTimeProvider())
            .EvaluateAsync(CancellationToken.None);

        Assert.True(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Degraded, result.Outcome);
        Assert.Equal([StorageReadinessCode.NoAreaConfigured], result.Codes);
    }

    [Fact]
    public async Task One_usable_and_one_missing_area_is_ready_and_degraded()
    {
        var usable = Area("first", "/tmp/first");
        var missing = Area("second", "/tmp/second");
        var result = await Probe(
                roots => roots.Select(root => root.Id == usable.Id.ToString("D")
                    ? Volume(root, available: true)
                    : Volume(root, available: false, StorageCapacityStatus.CapacityUnavailable, StorageAreaUnavailableReason.RootMissing)).ToList(),
                new FakeTimeProvider(), usable, missing)
            .EvaluateAsync(CancellationToken.None);

        Assert.True(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Degraded, result.Outcome);
        Assert.Equal([StorageReadinessCode.Unavailable, StorageReadinessCode.Usable], result.Codes);
    }

    [Fact]
    public async Task All_areas_missing_is_not_ready()
    {
        var first = Area("first", "/tmp/first");
        var second = Area("second", "/tmp/second");
        var result = await Probe(
                roots => roots.Select(root => Volume(root, available: false, StorageCapacityStatus.CapacityUnavailable, StorageAreaUnavailableReason.RootMissing)).ToList(),
                new FakeTimeProvider(), first, second)
            .EvaluateAsync(CancellationToken.None);

        Assert.False(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Fail, result.Outcome);
        Assert.Equal([StorageReadinessCode.Unavailable], result.Codes);
    }

    [Fact]
    public async Task All_areas_disabled_with_one_usable_area_is_ready_with_no_enabled_area()
    {
        var area = Area("drained", "/tmp/drained", enabled: false);
        var result = await Probe(AllAvailable, new FakeTimeProvider(), area).EvaluateAsync(CancellationToken.None);

        Assert.True(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Degraded, result.Outcome);
        Assert.Equal([StorageReadinessCode.NoEnabledArea, StorageReadinessCode.Usable], result.Codes);
    }

    [Fact]
    public async Task All_areas_disabled_and_none_usable_is_not_ready()
    {
        var area = Area("drained", "/tmp/drained", enabled: false);
        var result = await Probe(
                roots => roots.Select(root => Volume(root, available: false, StorageCapacityStatus.CapacityUnavailable, StorageAreaUnavailableReason.RootMissing)).ToList(),
                new FakeTimeProvider(), area)
            .EvaluateAsync(CancellationToken.None);

        Assert.False(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Fail, result.Outcome);
        Assert.Equal([StorageReadinessCode.NoEnabledArea, StorageReadinessCode.Unavailable], result.Codes);
    }

    [Fact]
    public async Task A_full_disk_is_degraded_and_still_ready()
    {
        var area = Area("full", "/tmp/full");
        var result = await Probe(
                roots => roots.Select(root => Volume(root, available: true, StorageCapacityStatus.Critical, diagnostic: StorageAreaDiagnostic.OutOfSpace)).ToList(),
                new FakeTimeProvider(), area)
            .EvaluateAsync(CancellationToken.None);

        Assert.True(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Degraded, result.Outcome);
        Assert.Equal([StorageReadinessCode.OutOfSpace, StorageReadinessCode.Usable], result.Codes);
    }

    [Fact]
    public async Task A_disabled_area_is_reported_but_does_not_gate_readiness()
    {
        var enabled = Area("enabled", "/tmp/enabled");
        var disabled = Area("disabled", "/tmp/disabled", enabled: false);
        var result = await Probe(
                roots => roots.Select(root => root.Id == enabled.Id.ToString("D")
                    ? Volume(root, available: true)
                    : Volume(root, available: false, StorageCapacityStatus.CapacityUnavailable, StorageAreaUnavailableReason.RootMissing)).ToList(),
                new FakeTimeProvider(), enabled, disabled)
            .EvaluateAsync(CancellationToken.None);

        Assert.True(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Degraded, result.Outcome);
        Assert.Equal([StorageReadinessCode.Unavailable, StorageReadinessCode.Usable], result.Codes);
    }

    [Fact]
    public async Task A_hanging_area_probe_is_started_once_for_many_requests()
    {
        var clock = new FakeTimeProvider();
        using var hang = new ManualResetEventSlim();
        var starts = 0;
        var area = Area("hanging", "/tmp/hanging");
        var probe = Probe(
            roots =>
            {
                Interlocked.Increment(ref starts);
                hang.Wait(TimeSpan.FromSeconds(30));
                return [Volume(roots[0], available: true)];
            },
            clock, area);
        try
        {
            var requests = Enumerable.Range(0, 100).Select(_ => probe.EvaluateAsync(CancellationToken.None)).ToArray();
            await AdvanceClockUntilAsync(clock, () => Volatile.Read(ref starts) == 1 && requests.All(request => request.IsCompleted));
            var results = await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(20));

            Assert.All(results, result => Assert.False(result.Ready));
            Assert.Equal(1, Volatile.Read(ref starts));
        }
        finally
        {
            hang.Set();
        }
    }

    [Fact]
    public async Task The_first_answer_waits_for_a_real_check_and_the_result_is_cached_briefly()
    {
        var clock = new FakeTimeProvider();
        var calls = 0;
        var area = Area("cached", "/tmp/cached");
        var probe = Probe(
            roots =>
            {
                calls++;
                return [Volume(roots[0], available: true)];
            },
            clock, area);

        var first = await probe.EvaluateAsync(CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.True(first.Ready);
        Assert.Equal([StorageReadinessCode.Usable], first.Codes);

        await probe.EvaluateAsync(CancellationToken.None);
        Assert.Equal(1, calls);

        clock.Advance(TimeSpan.FromSeconds(4));
        await probe.EvaluateAsync(CancellationToken.None);
        Assert.Equal(1, calls);

        clock.Advance(TimeSpan.FromSeconds(2));
        await probe.EvaluateAsync(CancellationToken.None);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Two_requests_at_once_with_a_slow_healthy_check_are_both_ready()
    {
        var starts = 0;
        var area = Area("slow", "/tmp/slow");
        var probe = Probe(
            roots =>
            {
                Interlocked.Increment(ref starts);
                Thread.Sleep(200);
                return [Volume(roots[0], available: true)];
            },
            new FakeTimeProvider(), area);

        var results = await Task.WhenAll(probe.EvaluateAsync(CancellationToken.None), probe.EvaluateAsync(CancellationToken.None));

        Assert.All(results, result => Assert.True(result.Ready));
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task The_area_list_is_loaded_before_it_is_read()
    {
        var area = Area("loaded", "/tmp/loaded");
        var catalog = new Catalog();
        catalog.Load = _ =>
        {
            catalog.Add(area);
            return Task.CompletedTask;
        };
        var probe = new StorageReadinessProbe(catalog, roots => [Volume(roots[0], available: true)], new FakeTimeProvider());

        var result = await probe.EvaluateAsync(CancellationToken.None);

        Assert.True(result.Ready);
        Assert.Equal([StorageReadinessCode.Usable], result.Codes);
    }

    [Fact]
    public async Task A_failed_area_list_load_is_not_ready()
    {
        var area = Area("unloaded", "/tmp/unloaded");
        var probe = ProbeWithLoad(AllAvailable, new FakeTimeProvider(),
            _ => throw new InvalidOperationException("The area list cannot be read."), area);

        var result = await probe.EvaluateAsync(CancellationToken.None);

        Assert.False(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Fail, result.Outcome);
        Assert.Equal([StorageReadinessCode.Unavailable], result.Codes);
    }

    [Fact]
    public async Task A_hanging_mount_does_not_hide_a_healthy_area()
    {
        var clock = new FakeTimeProvider();
        using var hang = new ManualResetEventSlim();
        var hanging = Area("hanging", "/tmp/hanging");
        var healthy = Area("healthy", "/tmp/healthy");
        var probe = Probe(
            roots =>
            {
                if (roots[0].Id == hanging.Id.ToString("D")) hang.Wait(TimeSpan.FromSeconds(30));
                return [Volume(roots[0], available: true)];
            },
            clock, hanging, healthy);
        try
        {
            var evaluate = probe.EvaluateAsync(CancellationToken.None);
            await AdvanceClockUntilAsync(clock, () => evaluate.IsCompleted);
            var result = await evaluate.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.True(result.Ready);
            Assert.Equal(StorageReadinessOutcome.Degraded, result.Outcome);
            Assert.Equal([StorageReadinessCode.Unavailable, StorageReadinessCode.Usable], result.Codes);
        }
        finally
        {
            hang.Set();
        }
    }

    [Fact]
    public async Task All_enabled_areas_broken_is_not_ready_even_when_a_disabled_area_works()
    {
        var enabled = Area("enabled", "/tmp/enabled");
        var disabled = Area("disabled", "/tmp/disabled", enabled: false);
        var probe = Probe(
            roots => roots[0].Id == disabled.Id.ToString("D")
                ? [Volume(roots[0], available: true)]
                : [Volume(roots[0], available: false, StorageCapacityStatus.CapacityUnavailable, StorageAreaUnavailableReason.RootMissing)],
            new FakeTimeProvider(), enabled, disabled);

        var result = await probe.EvaluateAsync(CancellationToken.None);

        Assert.False(result.Ready);
        Assert.Equal(StorageReadinessOutcome.Fail, result.Outcome);
    }

    [Fact]
    public async Task Ten_page_loads_while_an_area_hangs_start_one_measurement()
    {
        var clock = new FakeTimeProvider();
        using var hang = new ManualResetEventSlim();
        var starts = 0;
        var area = Area("hanging", "/tmp/hanging");
        var probe = Probe(
            roots =>
            {
                Interlocked.Increment(ref starts);
                hang.Wait(TimeSpan.FromSeconds(30));
                return [Volume(roots[0], available: true)];
            },
            clock, area);
        var root = CentralStorageAreas.CapacityRoot(area);
        try
        {
            var loads = Enumerable.Range(0, 10).Select(_ => probe.MeasureAsync(root, CancellationToken.None)).ToArray();
            await AdvanceClockUntilAsync(clock, () => Volatile.Read(ref starts) == 1 && loads.All(load => load.IsCompleted));
            var measurements = await Task.WhenAll(loads).WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(1, Volatile.Read(ref starts));
            Assert.All(measurements, measurement =>
            {
                Assert.True(measurement.TimedOut);
                Assert.Null(measurement.Capacity);
                Assert.Null(measurement.LastAnsweredAt);
            });
        }
        finally
        {
            hang.Set();
        }
    }

    [Fact]
    public async Task A_hanging_area_reports_the_time_of_its_last_real_answer()
    {
        var clock = new FakeTimeProvider();
        using var hang = new ManualResetEventSlim();
        var answeredAt = new DateTimeOffset(2026, 12, 24, 10, 15, 0, TimeSpan.Zero);
        clock.SetUtcNow(answeredAt);
        var starts = 0;
        var area = Area("flaky", "/tmp/flaky");
        var probe = Probe(
            roots =>
            {
                if (Interlocked.Increment(ref starts) > 1) hang.Wait(TimeSpan.FromSeconds(30));
                return [Volume(roots[0], available: true)];
            },
            clock, area);
        var root = CentralStorageAreas.CapacityRoot(area);
        try
        {
            var first = await probe.MeasureAsync(root, CancellationToken.None);
            Assert.False(first.TimedOut);
            Assert.Equal(answeredAt, first.LastAnsweredAt);

            clock.Advance(TimeSpan.FromMinutes(5));
            var secondTask = probe.MeasureAsync(root, CancellationToken.None);
            await AdvanceClockUntilAsync(clock, () => Volatile.Read(ref starts) == 2 && secondTask.IsCompleted);
            var second = await secondTask.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.True(second.TimedOut);
            Assert.Equal(answeredAt, second.LastAnsweredAt);
        }
        finally
        {
            hang.Set();
        }
    }
}
