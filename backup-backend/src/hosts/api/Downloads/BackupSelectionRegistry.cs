using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupSelectionRegistry(
    int capacityPerUser = 8,
    int capacityPerTenant = 16,
    int concurrentPerUser = 2,
    TimeSpan? lifetime = null,
    int capacityGlobal = 128,
    int concurrentPerTenant = 4,
    int concurrentGlobal = 16)
{
    private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromMinutes(15);
    private readonly Dictionary<Guid, Entry> _entries = new();
    private readonly Dictionary<Guid, int> _userStreams = new();
    private readonly Dictionary<TenantId, int> _tenantStreams = new();
    private int _globalStreams;
    private readonly object _sync = new();

    public void Register(Guid sessionId, Guid userId, TenantId tenantId, string cacheKey, BackupSelection selection)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            foreach (var key in _entries.Where(item => now - item.Value.Created > _lifetime).Select(item => item.Key).ToArray())
                _entries.Remove(key);
            var userEntries = _entries.Where(item => item.Value.UserId == userId).OrderBy(item => item.Value.Created).ToArray();
            foreach (var item in userEntries.Take(Math.Max(0, userEntries.Length - capacityPerUser + 1)))
                _entries.Remove(item.Key);
            var tenantEntries = _entries.Where(item => item.Value.TenantId == tenantId).OrderBy(item => item.Value.Created).ToArray();
            foreach (var item in tenantEntries.Take(Math.Max(0, tenantEntries.Length - capacityPerTenant + 1)))
                _entries.Remove(item.Key);
            var globalOverflow = Math.Max(0, _entries.Count - capacityGlobal + 1);
            if (globalOverflow > 0)
            {
                foreach (var item in _entries.OrderBy(item => item.Value.Created).Take(globalOverflow).ToArray())
                    _entries.Remove(item.Key);
            }
            _entries[sessionId] = new Entry(userId, tenantId, cacheKey, selection, now);
        }
    }

    public bool TryGet(Guid sessionId, out BackupSelection selection, out string cacheKey)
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
            _entries.Remove(sessionId);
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
        lock (_sync) _entries.Remove(sessionId);
    }

    private sealed record Entry(Guid UserId, TenantId TenantId, string CacheKey, BackupSelection Selection, DateTimeOffset Created);
}
