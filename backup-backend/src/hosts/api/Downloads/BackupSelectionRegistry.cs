using System.Collections.Concurrent;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupSelectionRegistry(int capacity = 1024, TimeSpan? lifetime = null)
{
    private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public void Register(Guid sessionId, BackupSelection selection, BackupArchiveIndex index)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in _entries.Where(item => now - item.Value.Created > _lifetime).Select(item => item.Key)) _entries.TryRemove(key, out _);
        if (_entries.Count >= capacity)
        {
            foreach (var key in _entries.OrderBy(item => item.Value.Created).Take(Math.Max(1, capacity / 8)).Select(item => item.Key))
                _entries.TryRemove(key, out _);
        }
        _entries[sessionId] = new Entry(selection, index, now);
    }

    public bool TryGet(Guid sessionId, out BackupSelection selection, out BackupArchiveIndex? index)
    {
        if (_entries.TryGetValue(sessionId, out var entry) && DateTimeOffset.UtcNow - entry.Created <= _lifetime)
        {
            selection = entry.Selection;
            index = entry.Index;
            return true;
        }
        _entries.TryRemove(sessionId, out _);
        selection = null!;
        index = null;
        return false;
    }

    public void Remove(Guid sessionId) => _entries.TryRemove(sessionId, out _);

    private sealed record Entry(BackupSelection Selection, BackupArchiveIndex Index, DateTimeOffset Created);
}
