using System.Collections.Concurrent;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveIndexCache(long maxBytes = BackupArchiveLimits.CacheBytes, TimeSpan? ttl = null)
{
    private readonly TimeSpan _ttl = ttl ?? BackupArchiveLimits.CacheTtl;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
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
        var task = _entries.GetOrAdd(key, _ => new Entry(new Lazy<Task<BackupArchiveIndex>>(() => loader(CancellationToken.None)), now, 0));
        try
        {
            var index = await task.Load.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                task.Bytes = index.MemoryBytes;
                task.LastUsed = DateTimeOffset.UtcNow;
                TotalBytes = _entries.Values.Sum(item => item.Bytes);
                while (TotalBytes > maxBytes)
                {
                    var oldest = _entries.Where(item => item.Value.Load.IsValueCreated && item.Value.Load.Value.IsCompletedSuccessfully)
                        .OrderBy(item => item.Value.LastUsed).FirstOrDefault();
                    if (oldest.Key is null) break;
                    if (_entries.TryRemove(oldest.Key, out var removed)) TotalBytes -= removed.Bytes;
                }
            }
            return index;
        }
        catch
        {
            if (task.Load.IsValueCreated && (task.Load.Value.IsFaulted || task.Load.Value.IsCanceled))
                _entries.TryRemove(new KeyValuePair<string, Entry>(key, task));
            throw;
        }
    }

    private void EvictExpired(DateTimeOffset now)
    {
        lock (_sync)
        {
            var expired = _entries.Where(item => now - item.Value.LastUsed > _ttl).Select(item => item.Key).ToArray();
            foreach (var key in expired)
            {
                if (_entries.TryRemove(key, out var removed)) TotalBytes -= removed.Bytes;
            }
        }
    }

    private sealed class Entry(Lazy<Task<BackupArchiveIndex>> load, DateTimeOffset lastUsed, long bytes)
    {
        public Lazy<Task<BackupArchiveIndex>> Load { get; } = load;
        public DateTimeOffset LastUsed { get; set; } = lastUsed;
        public long Bytes { get; set; } = bytes;
    }
}
