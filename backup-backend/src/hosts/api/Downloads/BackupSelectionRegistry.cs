using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Downloads;

public sealed record StoredBackupSelection(IReadOnlyList<string> Paths, long TotalSizeBytes, int FileCount, string Filename, string DisplayName, long EstimatedBytes);

public sealed class BackupSelectionRegistry(
    int capacityPerUser = 8,
    int capacityPerTenant = 16,
    int concurrentPerUser = 2,
    TimeSpan? lifetime = null,
    int capacityGlobal = 128,
    int concurrentPerTenant = 4,
    int concurrentGlobal = 16,
    long maxBytes = 16L * 1024 * 1024)
{
    private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromMinutes(15);
    private readonly Dictionary<Guid, Entry> _entries = new();
    private readonly Dictionary<Guid, int> _userStreams = new();
    private readonly Dictionary<TenantId, int> _tenantStreams = new();
    private int _globalStreams;
    private long _totalBytes;
    private readonly object _sync = new();

    public long TotalBytes
    {
        get { lock (_sync) return _totalBytes; }
    }

    public void Register(Guid sessionId, Guid userId, TenantId tenantId, string cacheKey, BackupSelection selection)
    {
        var estimated = 256L + selection.Filename.Length * 2L + selection.DisplayName.Length * 2L;
        foreach (var p in selection.Paths) estimated += 32L + p.Length * 2L;
        var stored = new StoredBackupSelection(selection.Paths, selection.TotalSizeBytes, selection.Files.Count, selection.Filename, selection.DisplayName, estimated);
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            foreach (var key in _entries.Where(item => now - item.Value.Created > _lifetime).Select(item => item.Key).ToArray())
                RemoveEntryLocked(key);
            var userEntries = _entries.Where(item => item.Value.UserId == userId).OrderBy(item => item.Value.Created).ToArray();
            foreach (var item in userEntries.Take(Math.Max(0, userEntries.Length - capacityPerUser + 1)))
                RemoveEntryLocked(item.Key);
            var tenantEntries = _entries.Where(item => item.Value.TenantId == tenantId).OrderBy(item => item.Value.Created).ToArray();
            foreach (var item in tenantEntries.Take(Math.Max(0, tenantEntries.Length - capacityPerTenant + 1)))
                RemoveEntryLocked(item.Key);
            var globalOverflow = Math.Max(0, _entries.Count - capacityGlobal + 1);
            if (globalOverflow > 0)
            {
                foreach (var item in _entries.OrderBy(item => item.Value.Created).Take(globalOverflow).ToArray())
                    RemoveEntryLocked(item.Key);
            }
            RemoveEntryLocked(sessionId);
            while (_totalBytes + estimated > maxBytes && _entries.Count > 0)
            {
                var oldest = _entries.OrderBy(item => item.Value.Created).First();
                RemoveEntryLocked(oldest.Key);
            }
            _entries[sessionId] = new Entry(userId, tenantId, cacheKey, stored, now);
            _totalBytes += estimated;
        }
    }

    public bool TryGet(Guid sessionId, out StoredBackupSelection selection, out string cacheKey)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (_entries.TryGetValue(sessionId, out var entry) && now - entry.Created <= _lifetime)
            {
                selection = entry.Selection;
                cacheKey = entry.CacheKey;
                return true;
            }
            RemoveEntryLocked(sessionId);
        }
        selection = null!;
        cacheKey = null!;
        return false;
    }

    public bool TryEnterStream(Guid userId) => TryEnterStream(userId, null);

    public bool TryEnterStream(Guid userId, TenantId? tenantId)
    {
        lock (_sync)
        {
            var userCount = _userStreams.GetValueOrDefault(userId);
            var tenantCount = tenantId is null ? 0 : _tenantStreams.GetValueOrDefault(tenantId);
            if (userCount >= concurrentPerUser || (tenantId is not null && tenantCount >= concurrentPerTenant) || _globalStreams >= concurrentGlobal)
                return false;
            _userStreams[userId] = userCount + 1;
            if (tenantId is not null) _tenantStreams[tenantId] = tenantCount + 1;
            _globalStreams++;
            return true;
        }
    }

    public void ReleaseStream(Guid userId) => ReleaseStream(userId, null);

    public void ReleaseStream(Guid userId, TenantId? tenantId)
    {
        lock (_sync)
        {
            if (_userStreams.TryGetValue(userId, out var userCount) && userCount > 0)
            {
                if (userCount == 1) _userStreams.Remove(userId);
                else _userStreams[userId] = userCount - 1;
            }
            if (tenantId is not null && _tenantStreams.TryGetValue(tenantId, out var tenantCount) && tenantCount > 0)
            {
                if (tenantCount == 1) _tenantStreams.Remove(tenantId);
                else _tenantStreams[tenantId] = tenantCount - 1;
            }
            if (_globalStreams > 0) _globalStreams--;
        }
    }

    public void Remove(Guid sessionId)
    {
        lock (_sync) RemoveEntryLocked(sessionId);
    }

    private void RemoveEntryLocked(Guid sessionId)
    {
        if (_entries.Remove(sessionId, out var removed))
            _totalBytes -= removed.Selection.EstimatedBytes;
    }

    private sealed record Entry(Guid UserId, TenantId TenantId, string CacheKey, StoredBackupSelection Selection, DateTimeOffset Created);
}
