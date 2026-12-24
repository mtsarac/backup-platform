using BackupPlatform.Api.Backups;
using BackupPlatform.Api.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Health;

public static class StorageReadinessCode
{
    public const string Usable = "usable";
    public const string Unavailable = "unavailable";
    public const string OutOfSpace = "out_of_space";
    public const string NoAreaConfigured = "no_area_configured";
    public const string NoEnabledArea = "no_enabled_area";
}

public static class StorageReadinessOutcome
{
    public const string Pass = "pass";
    public const string Degraded = "degraded";
    public const string Fail = "fail";
}

public sealed record StorageReadinessResult(string Outcome, IReadOnlyList<string> Codes, bool Conclusive = true)
{
    public bool Ready => Outcome != StorageReadinessOutcome.Fail;
}

public sealed class StorageReadinessProbe(
    IStorageAreaCatalog catalog,
    Func<IReadOnlyList<CentralAreaRoot>, IReadOnlyList<CentralVolumeCapacityState>> probe,
    TimeProvider time,
    ILogger<StorageReadinessProbe>? logger = null)
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan AreaProbeWait = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, AreaProbeState> _areas = new(StringComparer.Ordinal);
    private StorageReadinessResult? _cached;
    private DateTimeOffset _cachedAt;

    private sealed class AreaProbeState
    {
        public Task<CentralAreaCapacity?>? Running { get; set; }
        public CentralAreaCapacity? LastCapacity { get; set; }
        public DateTimeOffset? LastAnsweredAt { get; set; }
    }

    public async Task<StorageReadinessResult> EvaluateAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (_cached is not null && now - _cachedAt < CacheDuration) return _cached;
        }

        StorageReadinessResult result;
        try
        {
            await catalog.EnsureLoadedAsync(cancellationToken).WaitAsync(AreaProbeWait, time, cancellationToken);
            var areas = catalog.Areas;
            if (areas.Count == 0)
            {
                result = new(StorageReadinessOutcome.Degraded, [StorageReadinessCode.NoAreaConfigured]);
            }
            else
            {
                var roots = areas.Select(CentralStorageAreas.CapacityRoot).ToList();
                var probes = await Task.WhenAll(roots.Select(root => ProbeAsync(root, cancellationToken)));
                result = Aggregate(areas, probes);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            logger?.LogWarning("Storage area list load timed out.");
            result = new(StorageReadinessOutcome.Fail, [StorageReadinessCode.Unavailable], Conclusive: false);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("Storage readiness check failed ({ExceptionType}).", exception.GetType().Name);
            result = new(StorageReadinessOutcome.Fail, [StorageReadinessCode.Unavailable]);
        }

        if (!result.Conclusive) return result;
        lock (_gate)
        {
            _cached = result;
            _cachedAt = time.GetUtcNow();
        }
        return result;
    }

    public sealed record AreaMeasurement(CentralAreaCapacity? Capacity, DateTimeOffset? LastAnsweredAt, bool TimedOut);

    public async Task<AreaMeasurement> MeasureAsync(CentralAreaRoot root, CancellationToken cancellationToken)
    {
        Task<CentralAreaCapacity?> running;
        lock (_gate)
        {
            if (!_areas.TryGetValue(root.Id, out var state))
                _areas[root.Id] = state = new AreaProbeState();
            var existing = state.Running;
            if (existing is null)
            {
                existing = Task.Run(() => ProbeRoot(root), CancellationToken.None);
                state.Running = existing;
                var started = existing;
                _ = started.ContinueWith(_ =>
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(state.Running, started)) state.Running = null;
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            running = existing;
        }
        try
        {
            var capacity = await running.WaitAsync(AreaProbeWait, time, cancellationToken);
            lock (_gate)
            {
                var state = _areas[root.Id];
                if (capacity is not null)
                {
                    state.LastCapacity = capacity;
                    state.LastAnsweredAt = time.GetUtcNow();
                }
                return new AreaMeasurement(capacity, state.LastAnsweredAt, TimedOut: false);
            }
        }
        catch (TimeoutException)
        {
            lock (_gate)
            {
                var state = _areas[root.Id];
                return new AreaMeasurement(state.LastCapacity, state.LastAnsweredAt, TimedOut: true);
            }
        }
    }

    private sealed record AreaProbeOutcome(CentralAreaCapacity? Capacity, bool TimedOut);

    private async Task<AreaProbeOutcome> ProbeAsync(CentralAreaRoot root, CancellationToken cancellationToken)
    {
        var measurement = await MeasureAsync(root, cancellationToken);
        return new(measurement.TimedOut ? null : measurement.Capacity, measurement.TimedOut);
    }

    private CentralAreaCapacity? ProbeRoot(CentralAreaRoot root)
    {
        try
        {
            return probe([root]).SelectMany(volume => volume.Areas).FirstOrDefault(area => area.AreaId == root.Id);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("Storage area probe failed ({ExceptionType}).", exception.GetType().Name);
            return null;
        }
    }

    private static StorageReadinessResult Aggregate(IReadOnlyList<StorageAreaEntry> areas, AreaProbeOutcome[] probes)
    {
        var capacities = probes.Select(probe => probe.Capacity).ToArray();
        var usable = capacities.Count(capacity => capacity is { Available: true });
        var outOfSpace = capacities.Any(capacity => capacity is { Available: true, Diagnostic: StorageAreaDiagnostic.OutOfSpace });
        var unavailable = capacities.Any(capacity => capacity is null || !capacity.Available);
        var enabledCount = 0;
        var enabledUsable = false;
        for (var index = 0; index < areas.Count; index++)
        {
            if (!areas[index].Enabled) continue;
            enabledCount++;
            if (capacities[index] is { Available: true }) enabledUsable = true;
        }
        var ready = enabledCount == 0 ? usable > 0 : enabledUsable;
        var codes = new List<string>();
        if (usable > 0) codes.Add(StorageReadinessCode.Usable);
        if (outOfSpace) codes.Add(StorageReadinessCode.OutOfSpace);
        if (unavailable || usable == 0) codes.Add(StorageReadinessCode.Unavailable);
        if (enabledCount == 0) codes.Add(StorageReadinessCode.NoEnabledArea);
        codes.Sort(StringComparer.Ordinal);
        var outcome = !ready ? StorageReadinessOutcome.Fail
            : unavailable || outOfSpace || enabledCount == 0 ? StorageReadinessOutcome.Degraded
            : StorageReadinessOutcome.Pass;
        return new(outcome, codes, probes.All(probe => !probe.TimedOut));
    }
}
