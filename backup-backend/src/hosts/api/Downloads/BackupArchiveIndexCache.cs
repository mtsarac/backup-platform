using System.Collections.Concurrent;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveIndexCache(long maxBytes = BackupArchiveLimits.CacheBytes, TimeSpan? ttl = null, TimeSpan? negativeTtl = null)
{
    private readonly TimeSpan _ttl = ttl ?? BackupArchiveLimits.CacheTtl;
    private readonly TimeSpan _negativeTtl = negativeTtl ?? TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, NegativeEntry> _negative = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public long TotalBytes { get; private set; }
    public int Count => _entries.Count;

    public bool TryGet(string key, out BackupArchiveIndex index)
    {
        EvictExpired(DateTimeOffset.UtcNow);
        if (_entries.TryGetValue(key, out var entry) && entry.Load.IsValueCreated && entry.Load.Value.IsCompletedSuccessfully)
        {
            index = entry.Load.Value.Result;
            lock (_sync) entry.LastUsed = DateTimeOffset.UtcNow;
            return true;
        }
        index = null!;
        return false;
    }

    public async Task<BackupArchiveIndex> GetOrLoadAsync(string key, Func<CancellationToken, Task<BackupArchiveIndex>> loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        var now = DateTimeOffset.UtcNow;
        EvictExpired(now);
        if (_negative.TryGetValue(key, out var negative))
        {
            if (negative.ExpiresAt > now) throw new BackupArchiveException(negative.Code);
            _negative.TryRemove(new KeyValuePair<string, NegativeEntry>(key, negative));
        }

        Entry? created = null;
        var entry = _entries.GetOrAdd(key, _ =>
        {
            created = new Entry(new Lazy<Task<BackupArchiveIndex>>(() => RunLoadAsync(key, loader)), now, 0);
            return created;
        });

        async Task<BackupArchiveIndex> RunLoadAsync(string entryKey, Func<CancellationToken, Task<BackupArchiveIndex>> loadFn)
        {
            try
            {
                var evictedLarge = false;
                lock (_sync)
                {
                    while (TotalBytes >= maxBytes / 2)
                    {
                        var oldest = _entries.Where(item => item.Key != entryKey && item.Value.Load.IsValueCreated && item.Value.Load.Value.IsCompletedSuccessfully)
                            .OrderBy(item => item.Value.LastUsed).FirstOrDefault();
                        if (oldest.Key is null) break;
                        if (_entries.TryRemove(oldest.Key, out var removed))
                        {
                            TotalBytes -= removed.Bytes;
                            if (removed.Bytes >= 16L * 1024 * 1024) evictedLarge = true;
                        }
                    }
                }
                if (evictedLarge)
                {
                    GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                }
                var loaded = await loadFn(CancellationToken.None).ConfigureAwait(false);
                lock (_sync)
                {
                    if (_entries.TryGetValue(entryKey, out var current))
                    {
                        current.Bytes = loaded.MemoryBytes;
                        current.LastUsed = DateTimeOffset.UtcNow;
                    }
                    TotalBytes = _entries.Values.Sum(item => item.Bytes);
                    while (TotalBytes > maxBytes)
                    {
                        var oldest = _entries.Where(item => item.Value.Load.IsValueCreated && item.Value.Load.Value.IsCompletedSuccessfully)
                            .OrderBy(item => item.Value.LastUsed).FirstOrDefault();
                        if (oldest.Key is null) break;
                        if (_entries.TryRemove(oldest.Key, out var removed)) TotalBytes -= removed.Bytes;
                    }
                }
                return loaded;
            }
            catch (BackupArchiveException exception) when (exception.Code is "backup_too_large_to_browse" or "archive_damaged")
            {
                _negative[entryKey] = new NegativeEntry(exception.Code, DateTimeOffset.UtcNow + _negativeTtl);
                RemoveEntry(entryKey);
                throw;
            }
            catch
            {
                RemoveEntry(entryKey);
                throw;
            }
        }

        void RemoveEntry(string entryKey)
        {
            lock (_sync)
            {
                if (_entries.TryGetValue(entryKey, out var current) && (created is null || ReferenceEquals(current, created)))
                {
                    if (_entries.TryRemove(new KeyValuePair<string, Entry>(entryKey, current))) TotalBytes -= current.Bytes;
                }
            }
        }

        var loadedIndex = await entry.Load.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            entry.LastUsed = DateTimeOffset.UtcNow;
        }
        return loadedIndex;
    }

    private void EvictExpired(DateTimeOffset now)
    {
        lock (_sync)
        {
            var expired = _entries
                .Where(item => item.Value.Load.IsValueCreated && item.Value.Load.Value.IsCompleted && now - item.Value.LastUsed > _ttl)
                .Select(item => item.Key)
                .ToArray();
            foreach (var key in expired)
            {
                if (_entries.TryRemove(key, out var removed)) TotalBytes -= removed.Bytes;
            }
        }
        foreach (var item in _negative)
        {
            if (item.Value.ExpiresAt <= now) _negative.TryRemove(item);
        }
    }

    private sealed class Entry(Lazy<Task<BackupArchiveIndex>> load, DateTimeOffset lastUsed, long bytes)
    {
        public Lazy<Task<BackupArchiveIndex>> Load { get; } = load;
        public DateTimeOffset LastUsed { get; set; } = lastUsed;
        public long Bytes { get; set; } = bytes;
    }

    private sealed record NegativeEntry(string Code, DateTimeOffset ExpiresAt);
}
