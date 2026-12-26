using System.Collections.Concurrent;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupSelectionRegistry(int capacityPerUser = 8, int capacityPerTenant = 16, int concurrentPerUser = 2, TimeSpan? lifetime = null)
{
    private const int ConcurrentLimit = 2;
    private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly ConcurrentDictionary<Guid, int> _activeStreams = new();

    public void Register(Guid sessionId, Guid userId, TenantId tenantId, string cacheKey, BackupSelection selection)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in _entries.Where(item => now - item.Value.Created > _lifetime).Select(item => item.Key))
            _entries.TryRemove(key, out _);
        var userEntries = _entries.Where(item => item.Value.UserId == userId).OrderBy(item => item.Value.Created).ToArray();
        foreach (var item in userEntries.Take(Math.Max(0, userEntries.Length - capacityPerUser + 1)))
            _entries.TryRemove(item.Key, out _);
        var tenantEntries = _entries.Where(item => item.Value.TenantId == tenantId).OrderBy(item => item.Value.Created).ToArray();
        foreach (var item in tenantEntries.Take(Math.Max(0, tenantEntries.Length - capacityPerTenant + 1)))
            _entries.TryRemove(item.Key, out _);
        _entries[sessionId] = new Entry(userId, tenantId, cacheKey, selection, now);
    }

    public bool TryGet(Guid sessionId, out BackupSelection selection, out string cacheKey)
    {
        if (_entries.TryGetValue(sessionId, out var entry) && DateTimeOffset.UtcNow - entry.Created <= _lifetime)
        {
            selection = entry.Selection;
            cacheKey = entry.CacheKey;
            return true;
        }
        _entries.TryRemove(sessionId, out _);
        selection = null!;
        cacheKey = null!;
        return false;
    }

    public bool TryEnterStream(Guid userId)
    {
        while (true)
        {
            var current = _activeStreams.GetValueOrDefault(userId);
            if (current >= Math.Min(concurrentPerUser, ConcurrentLimit)) return false;
            if (_activeStreams.TryUpdate(userId, current + 1, current) || (_activeStreams.TryAdd(userId, 1) && current == 0)) return true;
        }
    }

    public void ReleaseStream(Guid userId)
    {
        while (true)
        {
            var current = _activeStreams.GetValueOrDefault(userId);
            if (current == 0) return;
            if (_activeStreams.TryUpdate(userId, current - 1, current)) return;
        }
    }

    public void Remove(Guid sessionId) => _entries.TryRemove(sessionId, out _);

    private sealed record Entry(Guid UserId, TenantId TenantId, string CacheKey, BackupSelection Selection, DateTimeOffset Created);
}
