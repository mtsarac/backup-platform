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

public sealed record CentralVolumeCapacity(
    bool Configured,
    string Status,
    long? TotalBytes,
    long? UsedBytes,
    long? FreeBytes,
    long? ReservedFreeBytes,
    bool UploadsAccepted,
    DateTimeOffset ReportedAt);

public sealed class CentralStorageCapacityClient(
    BackupStorageOptions options,
    IBackupStorageResolver? storages = null,
    TimeProvider? timeProvider = null,
    ILogger<CentralStorageCapacityClient>? logger = null,
    Func<string, (long TotalBytes, long UsedBytes, long FreeBytes)>? queryCapacity = null) : IPlatformStorageCapacityClient
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Func<string, (long TotalBytes, long UsedBytes, long FreeBytes)> _query = queryCapacity ?? FileSystemCapacity.Query;
    private readonly Lock _gate = new();
    private long _unwrittenReservedBytes;

    public Task<(long? TotalBytes, long? UsedBytes, long? FreeBytes)> QueryCapacityAsync(StorageConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var central = options.Central;
        var scope = central?.TenantScopes.FirstOrDefault(entry => Guid.TryParse(entry.Key, out var tenant) && tenant == connection.TenantId.Value).Value;
        if (central?.RootDirectory is not { } root || scope is null)
            throw new InvalidOperationException("No authorized Central filesystem is configured for this tenant.");
        var configured = new CentralStorageOptions(root, scope);
        central.CreateGuard()?.EnsureMounted();
        var (total, used, free) = _query(Path.Combine(configured.RootDirectory, "tenants", configured.TenantScope));
        return Task.FromResult<(long?, long?, long?)>((total, used, free));
    }

    public CentralVolumeCapacity ProbeVolume()
    {
        var now = _time.GetUtcNow();
        var target = ResolveVolumeTarget(null);
        if (target is null)
            return new CentralVolumeCapacity(false, StorageCapacityStatus.CapacityUnavailable, null, null, null, null, false, now);

        var (root, guard, settings) = target.Value;
        try
        {
            guard?.EnsureMounted();
            var (total, used, free) = _query(root);
            var reserved = settings?.ResolveReservedFreeBytes(total) ?? BackupCentralStorageSettings.ResolveDefaultReservedFreeBytes(total);
            long unwritten;
            lock (_gate)
            {
                unwritten = _unwrittenReservedBytes;
            }
            var status = StorageCapacityStatus.Evaluate(total, used, free);
            var uploadsAccepted = status != StorageCapacityStatus.CapacityUnavailable && free - unwritten > reserved;
            return new CentralVolumeCapacity(true, status, total, used, free, reserved, uploadsAccepted, now);
        }
        catch (Exception ex)
        {
            logger?.LogWarning("Central volume capacity query failed ({ExceptionType}).", ex.GetType().Name);
            return new CentralVolumeCapacity(true, StorageCapacityStatus.CapacityUnavailable, null, null, null, null, false, now);
        }
    }

    public CentralSpaceDecision TryReserveUpload(IStorageProvider storage, long length, out CentralUploadSpaceLease? lease)
    {
        ArgumentNullException.ThrowIfNull(storage);
        lease = null;
        if (length <= 0)
            return CentralSpaceDecision.InsufficientSpace;

        var target = ResolveVolumeTarget(storage);
        if (target is null)
            return CentralSpaceDecision.Accepted;

        var (root, guard, settings) = target.Value;
        lock (_gate)
        {
            try
            {
                guard?.EnsureMounted();
                var (total, _, free) = _query(root);
                var reserved = settings?.ResolveReservedFreeBytes(total) ?? BackupCentralStorageSettings.ResolveDefaultReservedFreeBytes(total);
                if (total <= 0 || free - _unwrittenReservedBytes < reserved || length > free - _unwrittenReservedBytes - reserved)
                    return CentralSpaceDecision.InsufficientSpace;

                _unwrittenReservedBytes += length;
                lease = new CentralUploadSpaceLease(this, root, guard, settings, length);
                return CentralSpaceDecision.Accepted;
            }
            catch (Exception ex)
            {
                logger?.LogWarning("Central upload space check failed ({ExceptionType}).", ex.GetType().Name);
                return CentralSpaceDecision.Unavailable;
            }
        }
    }

    private (string Root, CentralMountGuard? Guard, BackupCentralStorageSettings? Settings)? ResolveVolumeTarget(IStorageProvider? storage)
    {
        if (options.Central is { RootDirectory: { } configuredRoot } central && !string.IsNullOrWhiteSpace(configuredRoot))
            return (FileSystemStorageRoot.Normalize(configuredRoot), central.CreateGuard(), central);

        var provider = storage as CentralStorageProvider
            ?? storages?.ManagedStorages.Select(item => item.Provider).OfType<CentralStorageProvider>().FirstOrDefault();
        if (provider is not null)
            return (provider.Options.RootDirectory, provider.Options.MountGuard, options.Central);

        return null;
    }

    private bool CheckProgress(string root, CentralMountGuard? guard, BackupCentralStorageSettings? settings, long declared, ref long written, long bytesWritten)
    {
        lock (_gate)
        {
            var clamped = Math.Clamp(bytesWritten, written, declared);
            var delta = clamped - written;
            written = clamped;
            _unwrittenReservedBytes -= delta;
            guard?.EnsureMounted();
            var (total, _, free) = _query(root);
            var reserved = settings?.ResolveReservedFreeBytes(total) ?? BackupCentralStorageSettings.ResolveDefaultReservedFreeBytes(total);
            return total > 0 && free - _unwrittenReservedBytes >= reserved;
        }
    }

    private void Release(long declared, ref long written)
    {
        lock (_gate)
        {
            var remaining = declared - written;
            if (remaining > 0)
            {
                _unwrittenReservedBytes -= remaining;
                written = declared;
            }
        }
    }

    public sealed class CentralUploadSpaceLease(
        CentralStorageCapacityClient owner,
        string root,
        CentralMountGuard? guard,
        BackupCentralStorageSettings? settings,
        long declared) : IDisposable
    {
        private long _written;

        public bool CheckProgress(long bytesWritten) =>
            owner.CheckProgress(root, guard, settings, declared, ref _written, bytesWritten);

        public void Dispose() =>
            owner.Release(declared, ref _written);
    }
}
