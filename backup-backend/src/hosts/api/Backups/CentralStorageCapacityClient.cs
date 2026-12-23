using BackupPlatform.Api.Storage;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Storage;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using BackupPlatform.StorageProviders.Central;

namespace BackupPlatform.Api.Backups;

public enum CentralSpaceDecision
{
    Accepted,
    InsufficientSpace,
    Unavailable
}

public sealed class CentralStorageCapacityClient(
    BackupStorageOptions options,
    IBackupStorageResolver? storages = null,
    TimeProvider? timeProvider = null,
    ILogger<CentralStorageCapacityClient>? logger = null,
    Func<string, (long TotalBytes, long UsedBytes, long FreeBytes)>? queryCapacity = null,
    Func<IReadOnlyList<CentralAreaRoot>>? areas = null,
    Func<string, string>? volumeIdentity = null,
    Func<string, MountIdentity?>? mountIdentity = null,
    TimeSpan? probeWait = null) : IPlatformStorageCapacityClient
{
    private static readonly TimeSpan DefaultProbeWait = TimeSpan.FromSeconds(2);
    private const int ProbeAttempts = 3;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Func<string, (long TotalBytes, long UsedBytes, long FreeBytes)> _query = queryCapacity ?? FileSystemCapacity.Query;
    private readonly Func<string, string> _volume = volumeIdentity ?? PhysicalVolumeIdentity.For;
    private readonly Func<string, MountIdentity?> _mount = mountIdentity ?? (root => PhysicalVolumeIdentity.FindMountAt(root));
    private readonly TimeSpan _probeWait = probeWait ?? DefaultProbeWait;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _reservedByArea = [];
    private readonly Dictionary<Guid, MoveReservation> _moveReservations = [];
    private readonly Dictionary<string, string> _volumeByArea = [];
    private readonly Dictionary<string, long> _volumeGeneration = [];
    private readonly Lock _probeGate = new();
    private readonly Dictionary<string, AreaProbeState> _probes = [];

    private sealed class AreaProbeState
    {
        public Task<ReservationProbe?>? Running { get; set; }
    }

    private sealed record ReservationProbe(
        CentralAreaRoot Area,
        string Volume,
        long TotalBytes,
        long FreeBytes,
        long Generation,
        bool Available,
        string? UnavailableReason);

    private sealed record AreaProbe(
        CentralAreaRoot Area,
        string VolumeId,
        long? TotalBytes,
        long? UsedBytes,
        long? FreeBytes,
        long ReservedFreeBytes,
        string Status,
        bool Available,
        string? UnavailableReason,
        string? Diagnostic);

    public Task<(long? TotalBytes, long? UsedBytes, long? FreeBytes)> QueryCapacityAsync(StorageConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = options.Central?.ScopeFor(connection.TenantId.Value);
        if (scope is null)
            throw new InvalidOperationException("No authorized Central filesystem is configured for this tenant.");
        if (storages?.Resolve(connection.TenantId, StorageProviderTypes.Central, StorageProviderTypes.Central) is not CentralStorageProvider area)
            throw new InvalidOperationException("No authorized Central filesystem is configured for this tenant.");
        var (total, used, free) = _query(Path.Combine(area.Options.RootDirectory, "tenants", area.Options.TenantScope));
        return Task.FromResult<(long?, long?, long?)>((total, used, free));
    }

    public IReadOnlyList<CentralVolumeCapacityState> ProbeVolumes() => ProbeVolumes(Areas());

    public IReadOnlyList<CentralVolumeCapacityState> ProbeVolumes(IReadOnlyList<CentralAreaRoot> roots)
    {
        var probes = roots.Select(ProbeArea).ToList();
        return BuildVolumes(probes);
    }

    private IReadOnlyList<CentralVolumeCapacityState> BuildVolumes(IReadOnlyList<AreaProbe> probes)
    {
        var volumes = new List<CentralVolumeCapacityState>();
        foreach (var group in probes.GroupBy(probe => probe.VolumeId))
        {
            var members = group.ToList();
            var usable = members.Where(member => member.Available).ToList();
            var total = usable.Count > 0 ? usable[0].TotalBytes : null;
            var used = usable.Count > 0 ? usable[0].UsedBytes : null;
            var free = usable.Count > 0 ? usable.Min(member => member.FreeBytes) : null;
            var reserved = members.Sum(member => member.ReservedFreeBytes);
            long inFlight;
            lock (_gate)
            {
                inFlight = members.Sum(member => _reservedByArea.GetValueOrDefault(member.Area.Id));
            }
            var allocatable = free is { } bytes ? Math.Max(0, bytes - reserved - inFlight) : 0;
            var status = usable.Count == 0 ? StorageCapacityStatus.CapacityUnavailable
                : usable.Any(member => member.Status == StorageCapacityStatus.Critical) ? StorageCapacityStatus.Critical
                : usable.Any(member => member.Status == StorageCapacityStatus.Warning) ? StorageCapacityStatus.Warning
                : StorageCapacityStatus.Available;
            var areaCapacities = members.Select(member => new CentralAreaCapacity(
                member.Area.Id, member.Area.RootDirectory, member.TotalBytes, member.UsedBytes, member.FreeBytes,
                member.ReservedFreeBytes, allocatable, member.Status, member.Available,
                member.UnavailableReason, member.Diagnostic)).ToList();
            volumes.Add(new CentralVolumeCapacityState(group.Key, members.Count > 1, areaCapacities, total, used, free, reserved, allocatable, status, allocatable > 0));
        }
        return volumes;
    }

    private AreaProbe ProbeArea(CentralAreaRoot area)
    {
        var volume = _volume(area.RootDirectory);
        if (!Directory.Exists(area.RootDirectory))
            return Unavailable(area, volume, StorageAreaUnavailableReason.RootMissing);
        if (!StorageAreaRoot.CanRead(area.RootDirectory))
            return Unavailable(area, volume, StorageAreaUnavailableReason.Unreadable);
        if (area.MountCheckRequired)
        {
            var mount = _mount(area.RootDirectory);
            if (mount is null)
                return Unavailable(area, volume, StorageAreaUnavailableReason.MountSourceUnknown);
            if (!PhysicalVolumeIdentity.IsMountPoint(mount, area.RootDirectory))
                return Unavailable(area, volume, StorageAreaUnavailableReason.NotMount);
            if (!string.Equals(mount.Source, area.MountSource, StringComparison.Ordinal))
                return Unavailable(area, volume, StorageAreaUnavailableReason.MountMismatch);
        }

        long total;
        long used;
        long free;
        try
        {
            (total, used, free) = _query(area.RootDirectory);
        }
        catch (DirectoryNotFoundException)
        {
            return Unavailable(area, volume, StorageAreaUnavailableReason.RootMissing);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("Central volume capacity query failed ({ExceptionType}).", exception.GetType().Name);
            return Unavailable(area, volume, StorageAreaUnavailableReason.Unreadable);
        }

        if (free > 0 && !StorageAreaRoot.CanWrite(area.RootDirectory))
            return Unavailable(area, volume, StorageAreaUnavailableReason.NotWritable);

        var reserved = area.ReservedFreeBytes ?? CentralStorageAreas.DefaultReservedFreeBytes(total);
        var available = total > 0;
        return new AreaProbe(area, volume, total, used, free, reserved, StorageCapacityStatus.Evaluate(total, used, free), available,
            available ? null : StorageAreaUnavailableReason.Unreadable,
            available && free <= 0 ? StorageAreaDiagnostic.OutOfSpace : null);
    }

    private static AreaProbe Unavailable(CentralAreaRoot area, string volume, string reason) =>
        new(area, volume, null, null, null, area.ReservedFreeBytes ?? 0, StorageCapacityStatus.CapacityUnavailable, false, reason, null);

    private ReservationProbe? Probe(CentralAreaRoot area)
    {
        Task<ReservationProbe?> running;
        lock (_probeGate)
        {
            if (!_probes.TryGetValue(area.Id, out var state))
                _probes[area.Id] = state = new AreaProbeState();
            running = state.Running ??= StartProbe(area, state);
        }
        try
        {
            return running.Wait(_probeWait) ? running.Result : null;
        }
        catch (AggregateException)
        {
            return null;
        }
    }

    private Task<ReservationProbe?> StartProbe(CentralAreaRoot area, AreaProbeState state)
    {
        var running = Task.Run(() => ProbeRoot(area), CancellationToken.None);
        _ = running.ContinueWith(_ =>
        {
            lock (_probeGate)
            {
                if (ReferenceEquals(state.Running, running)) state.Running = null;
                if (state.Running is null && _probes.TryGetValue(area.Id, out var current) && ReferenceEquals(current, state))
                    _probes.Remove(area.Id);
            }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return running;
    }

    private ReservationProbe? ProbeRoot(CentralAreaRoot area)
    {
        var volume = "";
        try
        {
            volume = _volume(area.RootDirectory);
            if (string.IsNullOrWhiteSpace(volume)) return null;
            if (!Directory.Exists(area.RootDirectory))
                return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.RootMissing);
            if (!StorageAreaRoot.CanRead(area.RootDirectory))
                return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.Unreadable);
            area.MountGuard?.EnsureMounted();
            if (area.MountCheckRequired)
            {
                var mount = _mount(area.RootDirectory);
                if (mount is null)
                    return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.MountSourceUnknown);
                if (!PhysicalVolumeIdentity.IsMountPoint(mount, area.RootDirectory))
                    return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.NotMount);
                if (!string.Equals(mount.Source, area.MountSource, StringComparison.Ordinal))
                    return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.MountMismatch);
            }

            long generation;
            lock (_gate) generation = _volumeGeneration.GetValueOrDefault(volume);

            long total;
            long used;
            long free;
            try
            {
                (total, used, free) = _query(area.RootDirectory);
            }
            catch (DirectoryNotFoundException)
            {
                return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.RootMissing);
            }
            catch (Exception exception)
            {
                logger?.LogWarning("Central volume capacity query failed ({ExceptionType}).", exception.GetType().Name);
                return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.Unreadable);
            }

            if (free > 0 && !StorageAreaRoot.CanWrite(area.RootDirectory))
                return ReservationUnavailable(area, volume, StorageAreaUnavailableReason.NotWritable);

            if (!string.Equals(_volume(area.RootDirectory), volume, StringComparison.Ordinal))
                return null;

            var available = total > 0;
            return new ReservationProbe(area, volume, total, free, generation, available,
                available ? null : StorageAreaUnavailableReason.Unreadable);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("Central storage probe failed ({ExceptionType}).", exception.GetType().Name);
            return volume.Length == 0 ? null : ReservationUnavailable(area, volume, StorageAreaUnavailableReason.Unreadable);
        }
    }

    private static ReservationProbe ReservationUnavailable(CentralAreaRoot area, string volume, string reason) =>
        new(area, volume, 0, 0, 0, false, reason);

    private bool PublishProbe(ReservationProbe probe)
    {
        if (_volumeGeneration.GetValueOrDefault(probe.Volume) != probe.Generation) return false;
        if (_volumeByArea.TryGetValue(probe.Area.Id, out var previous) && previous != probe.Volume)
        {
            Bump(previous);
            Bump(probe.Volume);
            _volumeByArea[probe.Area.Id] = probe.Volume;
            return false;
        }
        _volumeByArea[probe.Area.Id] = probe.Volume;
        return true;
    }

    private void Bump(string volume) =>
        _volumeGeneration[volume] = _volumeGeneration.GetValueOrDefault(volume) + 1;

    private IReadOnlyList<CentralAreaRoot> MembersOnVolume(string volume, CentralAreaRoot current)
    {
        var members = Areas().Where(area =>
            area.Id == current.Id ||
            (_volumeByArea.TryGetValue(area.Id, out var recorded) && recorded == volume)).ToList();
        if (members.All(area => area.Id != current.Id)) members.Add(current);
        return members;
    }

    private long InFlightOnVolume(IReadOnlyList<CentralAreaRoot> members)
    {
        var inFlight = members.Sum(member => _reservedByArea.GetValueOrDefault(member.Id));
        foreach (var pair in _reservedByArea)
        {
            if (_volumeByArea.ContainsKey(pair.Key)) continue;
            if (members.Any(member => member.Id == pair.Key)) continue;
            inFlight += pair.Value;
        }
        return inFlight;
    }

    public CentralSpaceDecision TryReserveUpload(IStorageProvider storage, long length, out CentralUploadSpaceLease? lease)
    {
        ArgumentNullException.ThrowIfNull(storage);
        lease = null;
        if (length <= 0)
            return CentralSpaceDecision.InsufficientSpace;

        var area = AreaFor(storage);
        if (area is null)
            return CentralSpaceDecision.Accepted;

        for (var attempt = 0; attempt < ProbeAttempts; attempt++)
        {
            var probe = Probe(area);
            if (probe is null || !probe.Available)
                return CentralSpaceDecision.Unavailable;
            lock (_gate)
            {
                if (!PublishProbe(probe)) continue;
                var members = MembersOnVolume(probe.Volume, area);
                var reserved = members.Sum(member => member.ReservedFreeBytes ?? CentralStorageAreas.DefaultReservedFreeBytes(probe.TotalBytes));
                var inFlight = InFlightOnVolume(members);
                if (probe.TotalBytes <= 0 || probe.FreeBytes - inFlight < reserved || length > probe.FreeBytes - inFlight - reserved)
                    return CentralSpaceDecision.InsufficientSpace;

                _reservedByArea[area.Id] = _reservedByArea.GetValueOrDefault(area.Id) + length;
                lease = new CentralUploadSpaceLease(this, area, length);
                return CentralSpaceDecision.Accepted;
            }
        }
        return CentralSpaceDecision.Unavailable;
    }

    private sealed record MoveReservation(string AreaId, long Remaining);

    public bool TryReserveMove(Guid moveId, Guid areaId, long length)
    {
        if (length < 0) return false;
        lock (_gate)
        {
            if (_moveReservations.ContainsKey(moveId)) return false;
        }
        var area = Areas().FirstOrDefault(candidate => candidate.Id == areaId.ToString("D"));
        if (area is null) return false;
        if (length == 0)
        {
            lock (_gate)
            {
                if (_moveReservations.ContainsKey(moveId)) return false;
                _moveReservations[moveId] = new MoveReservation(area.Id, 0);
                return true;
            }
        }
        for (var attempt = 0; attempt < ProbeAttempts; attempt++)
        {
            var probe = Probe(area);
            if (probe is null || !probe.Available) return false;
            lock (_gate)
            {
                if (!PublishProbe(probe)) continue;
                if (_moveReservations.ContainsKey(moveId)) return false;
                var members = MembersOnVolume(probe.Volume, area);
                var reserved = members.Sum(member => member.ReservedFreeBytes ?? CentralStorageAreas.DefaultReservedFreeBytes(probe.TotalBytes));
                var inFlight = InFlightOnVolume(members);
                if (probe.FreeBytes - inFlight < reserved || length > probe.FreeBytes - inFlight - reserved) return false;
                _moveReservations[moveId] = new MoveReservation(area.Id, length);
                _reservedByArea[area.Id] = _reservedByArea.GetValueOrDefault(area.Id) + length;
                return true;
            }
        }
        return false;
    }

    public void RestoreMoveReservation(Guid moveId, Guid areaId, long remainingBytes)
    {
        if (remainingBytes <= 0) return;
        lock (_gate)
        {
            if (_moveReservations.ContainsKey(moveId)) return;
            var id = areaId.ToString("D");
            _moveReservations[moveId] = new MoveReservation(id, remainingBytes);
            _reservedByArea[id] = _reservedByArea.GetValueOrDefault(id) + remainingBytes;
        }
    }

    public bool ReduceMoveReservation(Guid moveId, long bytesCopied)
    {
        for (var attempt = 0; attempt < ProbeAttempts; attempt++)
        {
            MoveReservation? reservation;
            lock (_gate)
            {
                if (!_moveReservations.TryGetValue(moveId, out reservation) || bytesCopied <= 0) return true;
                if (Math.Min(bytesCopied, reservation.Remaining) <= 0) return true;
            }
            var area = Areas().FirstOrDefault(candidate => candidate.Id == reservation.AreaId);
            if (area is null)
            {
                lock (_gate)
                {
                    if (!_moveReservations.TryGetValue(moveId, out var current)) return true;
                    var delta = Math.Min(bytesCopied, current.Remaining);
                    if (delta <= 0) return true;
                    Consume(current.AreaId, delta);
                    _moveReservations[moveId] = current with { Remaining = current.Remaining - delta };
                    return true;
                }
            }
            var probe = Probe(area);
            if (probe is null || !probe.Available) return false;
            lock (_gate)
            {
                if (!PublishProbe(probe)) continue;
                if (!_moveReservations.TryGetValue(moveId, out var current)) return true;
                var delta = Math.Min(bytesCopied, current.Remaining);
                if (delta <= 0) return true;
                Consume(current.AreaId, delta);
                _moveReservations[moveId] = current with { Remaining = current.Remaining - delta };
                var members = MembersOnVolume(probe.Volume, area);
                var reserved = members.Sum(member => member.ReservedFreeBytes ?? CentralStorageAreas.DefaultReservedFreeBytes(probe.TotalBytes));
                return probe.FreeBytes - InFlightOnVolume(members) >= reserved;
            }
        }
        return false;
    }

    public void ReleaseMoveReservation(Guid moveId)
    {
        lock (_gate)
        {
            if (!_moveReservations.Remove(moveId, out var reservation)) return;
            Consume(reservation.AreaId, reservation.Remaining);
        }
    }

    public bool TryReserveMoveExtra(Guid moveId, long extraBytes)
    {
        if (extraBytes <= 0) return true;
        for (var attempt = 0; attempt < ProbeAttempts; attempt++)
        {
            MoveReservation? reservation;
            lock (_gate)
            {
                if (!_moveReservations.TryGetValue(moveId, out reservation)) return false;
            }
            var area = Areas().FirstOrDefault(candidate => candidate.Id == reservation.AreaId);
            if (area is null) return false;
            var probe = Probe(area);
            if (probe is null || !probe.Available) return false;
            lock (_gate)
            {
                if (!PublishProbe(probe)) continue;
                if (!_moveReservations.TryGetValue(moveId, out reservation)) return false;
                var members = MembersOnVolume(probe.Volume, area);
                var reserved = members.Sum(member => member.ReservedFreeBytes ?? CentralStorageAreas.DefaultReservedFreeBytes(probe.TotalBytes));
                var inFlight = InFlightOnVolume(members);
                if (probe.FreeBytes - inFlight < reserved || extraBytes > probe.FreeBytes - inFlight - reserved) return false;
                _reservedByArea[area.Id] = _reservedByArea.GetValueOrDefault(area.Id) + extraBytes;
                _moveReservations[moveId] = reservation with { Remaining = reservation.Remaining + extraBytes };
                return true;
            }
        }
        return false;
    }

    public void ReleaseMoveReservationBytes(Guid moveId, long bytes)
    {
        if (bytes <= 0) return;
        lock (_gate)
        {
            if (!_moveReservations.TryGetValue(moveId, out var reservation)) return;
            var delta = Math.Min(bytes, reservation.Remaining);
            if (delta <= 0) return;
            Consume(reservation.AreaId, delta);
            _moveReservations[moveId] = reservation with { Remaining = reservation.Remaining - delta };
        }
    }

    public void SetMoveReservation(Guid moveId, long remainingBytes)
    {
        lock (_gate)
        {
            if (!_moveReservations.TryGetValue(moveId, out var reservation)) return;
            var remaining = Math.Max(0, remainingBytes);
            var delta = reservation.Remaining - remaining;
            if (delta > 0) Consume(reservation.AreaId, delta);
            else if (delta < 0)
                _reservedByArea[reservation.AreaId] = _reservedByArea.GetValueOrDefault(reservation.AreaId) - delta;
            _moveReservations[moveId] = reservation with { Remaining = remaining };
        }
    }

    private IReadOnlyList<CentralAreaRoot> Areas() => areas?.Invoke() ?? [];

    private CentralAreaRoot? AreaFor(IStorageProvider storage)
    {
        var configured = Areas();
        if (storage is CentralStorageProvider provider)
        {
            var root = FileSystemStorageRoot.Normalize(provider.Options.RootDirectory);
            var match = configured.FirstOrDefault(area =>
                string.Equals(FileSystemStorageRoot.Normalize(area.RootDirectory), root, StringComparison.Ordinal));
            return match ?? new CentralAreaRoot(root, root, MountGuard: provider.Options.MountGuard);
        }
        return configured.Count == 1 ? configured[0] : null;
    }

    private bool CheckProgress(CentralAreaRoot area, long declared, ref long written, long bytesWritten)
    {
        for (var attempt = 0; attempt < ProbeAttempts; attempt++)
        {
            var probe = Probe(area);
            if (probe is null || !probe.Available) return false;
            lock (_gate)
            {
                if (!PublishProbe(probe)) continue;
                var clamped = Math.Clamp(bytesWritten, written, declared);
                var delta = clamped - written;
                written = clamped;
                if (delta > 0) Consume(area.Id, delta);
                var members = MembersOnVolume(probe.Volume, area);
                var reserved = members.Sum(member => member.ReservedFreeBytes ?? CentralStorageAreas.DefaultReservedFreeBytes(probe.TotalBytes));
                return probe.FreeBytes - InFlightOnVolume(members) >= reserved;
            }
        }
        return false;
    }

    private void Release(CentralAreaRoot area, long declared, ref long written)
    {
        lock (_gate)
        {
            var remaining = declared - written;
            if (remaining <= 0) return;
            Consume(area.Id, remaining);
            written = declared;
        }
    }

    private void Consume(string areaId, long bytes)
    {
        var remaining = _reservedByArea.GetValueOrDefault(areaId) - bytes;
        if (remaining > 0) _reservedByArea[areaId] = remaining;
        else _reservedByArea.Remove(areaId);
        if (_volumeByArea.TryGetValue(areaId, out var volume))
        {
            Bump(volume);
            return;
        }
        foreach (var key in _volumeGeneration.Keys.ToList()) Bump(key);
    }

    public sealed class CentralUploadSpaceLease(
        CentralStorageCapacityClient owner,
        CentralAreaRoot area,
        long declared) : IDisposable
    {
        private long _written;

        public bool CheckProgress(long bytesWritten) =>
            owner.CheckProgress(area, declared, ref _written, bytesWritten);

        public void Dispose() =>
            owner.Release(area, declared, ref _written);
    }
}
