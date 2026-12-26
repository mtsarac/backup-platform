using BackupPlatform.Contracts.Files;

namespace BackupPlatform.Api.Backups;

public sealed class FileBrowseStore(TimeProvider time)
{
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan CreateDirectoryPendingLifetime = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CompletedLifetime = TimeSpan.FromMinutes(5);

    private sealed class Record
    {
        public required Guid Id;
        public required Guid TenantId;
        public required Guid AgentId;
        public required string Kind;
        public string? Reference;
        public required string RelativePath;
        public string? DirectoryName;
        public required DateTimeOffset CreatedAt;
        public DateTimeOffset? ClaimedAt;
        public DateTimeOffset? CompletedAt;
        public string Status = "pending";
        public string? ErrorCode;
        public IReadOnlyList<FileBrowseEntry> Entries = [];
        public bool Truncated;
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Record> _records = [];

    public FileBrowseStatus Create(Guid tenantId, Guid agentId, string kind, string? reference, string relativePath)
    {
        var normalized = FileBrowsePaths.Normalize(relativePath);
        lock (_gate)
        {
            PurgeExpired();
            var cached = _records.Values.FirstOrDefault(r => r.TenantId == tenantId && r.AgentId == agentId
                && r.Status == "completed" && r.Kind == kind && r.Reference == reference && r.RelativePath == normalized
                && r.CompletedAt is { } at && time.GetUtcNow() - at <= CacheLifetime);
            if (cached is not null) return View(cached, cached: true);
            var record = new Record
            {
                Id = Guid.NewGuid(), TenantId = tenantId, AgentId = agentId, Kind = kind,
                Reference = reference, RelativePath = normalized, CreatedAt = time.GetUtcNow()
            };
            _records.Add(record.Id, record);
            return View(record, cached: false);
        }
    }

    public FileBrowseStatus CreateDirectory(Guid tenantId, Guid agentId, string reference, string relativePath, string directoryName)
    {
        var normalized = FileBrowsePaths.Normalize(relativePath);
        lock (_gate)
        {
            PurgeExpired();
            var existing = _records.Values.FirstOrDefault(r => r.TenantId == tenantId && r.AgentId == agentId
                && r.Kind == FileBrowseKinds.CreateDirectory && r.Reference == reference
                && r.RelativePath == normalized && r.DirectoryName == directoryName
                && r.Status is "pending" or "claimed");
            if (existing is not null) return View(existing, cached: false);
            var record = new Record
            {
                Id = Guid.NewGuid(), TenantId = tenantId, AgentId = agentId, Kind = FileBrowseKinds.CreateDirectory,
                Reference = reference, RelativePath = normalized, DirectoryName = directoryName, CreatedAt = time.GetUtcNow()
            };
            _records.Add(record.Id, record);
            return View(record, cached: false);
        }
    }

    public FileBrowseTaskRequest? Claim(Guid tenantId, Guid agentId)
    {
        lock (_gate)
        {
            PurgeExpired();
            var next = _records.Values
                .Where(r => r.TenantId == tenantId && r.AgentId == agentId && r.Status == "pending")
                .OrderBy(r => r.CreatedAt).FirstOrDefault();
            if (next is null) return null;
            next.Status = "claimed";
            next.ClaimedAt = time.GetUtcNow();
            return new FileBrowseTaskRequest
            {
                TaskId = next.Id, TenantId = tenantId, AgentId = agentId,
                Kind = next.Kind, Reference = next.Reference, RelativePath = next.RelativePath,
                DirectoryName = next.DirectoryName
            };
        }
    }

    public bool Complete(Guid tenantId, Guid agentId, Guid taskId, FileBrowseCompletion completion)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(taskId, out var record) || record.TenantId != tenantId || record.AgentId != agentId
                || record.Status is not ("pending" or "claimed"))
                return false;
            record.CompletedAt = time.GetUtcNow();
            if (!completion.Succeeded)
            {
                record.Status = "failed";
                record.ErrorCode = completion.ErrorCode ?? FileBrowseFailureCodes.Unavailable;
                return true;
            }
            if (!EntriesValid(record, completion.Entries))
            {
                record.Status = "failed";
                record.ErrorCode = FileBrowseFailureCodes.InvalidPath;
                return true;
            }
            record.Status = "completed";
            record.Entries = completion.Entries.ToArray();
            record.Truncated = completion.Truncated;
            if (record.Kind == FileBrowseKinds.CreateDirectory)
            {
                InvalidateCachedListing(tenantId, agentId, record.Reference, record.RelativePath);
            }
            return true;
        }
    }

    public FileBrowseStatus? Get(Guid tenantId, Guid id)
    {
        lock (_gate)
        {
            PurgeExpired();
            return _records.TryGetValue(id, out var record) && record.TenantId == tenantId ? View(record, cached: false) : null;
        }
    }

    private static bool EntriesValid(Record record, IReadOnlyList<FileBrowseEntry> entries)
    {
        if (entries.Count > FileBrowseProtocol.MaximumEntries) return false;
        if (record.Kind == FileBrowseKinds.CreateDirectory)
        {
            var expectedRelative = record.RelativePath.Length == 0 ? record.DirectoryName : record.RelativePath + "/" + record.DirectoryName;
            if (entries.Count != 1 || !entries[0].IsDirectory || entries[0].Name != record.DirectoryName
                || entries[0].RelativePath != expectedRelative) return false;
        }
        foreach (var entry in entries)
        {
            if (entry.Name.Length == 0 || entry.Name.Contains('/') || entry.Name.Contains('\\') || entry.Name.Any(char.IsControl)) return false;
            if (entry.SizeBytes is < 0 || entry.TotalBytes is < 0 || entry.FreeBytes is < 0) return false;
            if (record.Kind == FileBrowseKinds.Roots)
            {
                if (!FileBrowsePaths.IsValidReference(entry.RelativePath)) return false;
            }
            else if (!FileBrowsePaths.EntryInside(record.RelativePath, entry.RelativePath)) return false;
        }
        return true;
    }

    private void InvalidateCachedListing(Guid tenantId, Guid agentId, string? reference, string relativePath)
    {
        foreach (var pair in _records.ToArray())
        {
            var item = pair.Value;
            if (item.TenantId == tenantId && item.AgentId == agentId && item.Kind == FileBrowseKinds.Entries
                && item.Reference == reference && item.RelativePath == relativePath && item.Status == "completed")
            {
                _records.Remove(pair.Key);
            }
        }
    }

    private void PurgeExpired()
    {
        var now = time.GetUtcNow();
        foreach (var pair in _records.ToArray())
        {
            var record = pair.Value;
            var lifetime = record.Kind == FileBrowseKinds.CreateDirectory ? CreateDirectoryPendingLifetime : PendingLifetime;
            if (record.Status is "pending" or "claimed" && now - record.CreatedAt > lifetime)
            {
                record.Status = "failed";
                record.ErrorCode = FileBrowseFailureCodes.Timeout;
                record.CompletedAt = now;
            }
            if (record.CompletedAt is { } at && now - at > CompletedLifetime) _records.Remove(pair.Key);
        }
    }

    private static FileBrowseStatus View(Record record, bool cached) => new()
    {
        Id = record.Id,
        Status = record.Status,
        Kind = record.Kind,
        Reference = record.Reference,
        RelativePath = record.RelativePath,
        Entries = record.Status == "completed" ? record.Entries : [],
        Truncated = record.Truncated,
        ErrorCode = record.ErrorCode,
        RoundTripMs = record.CompletedAt is { } done ? (done - record.CreatedAt).TotalMilliseconds : null,
        ClaimWaitMs = record.ClaimedAt is { } claimed ? (claimed - record.CreatedAt).TotalMilliseconds : null,
        AgentMs = record.ClaimedAt is { } from && record.CompletedAt is { } to ? (to - from).TotalMilliseconds : null,
        Cached = cached
    };
}
