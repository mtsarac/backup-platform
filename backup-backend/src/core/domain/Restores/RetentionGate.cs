using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public sealed record RetentionCopy(Guid ReplicaId, bool Readable, bool Justifies, bool Committed, bool ByUser = false);

public sealed record RetentionBackup(Guid ArtifactId, DateTimeOffset FinishedAt, bool Successful, bool Unplaceable, IReadOnlyList<RetentionCopy> Copies);

public sealed class RetentionGate
{
    private readonly IReadOnlyList<RetentionBackup> _backups;
    private readonly Dictionary<Guid, RestoreChainMember> _members;
    private readonly Dictionary<Guid, Guid> _artifactByReplica;
    private readonly bool _everyCopyReadable;
    private readonly List<(DateTimeOffset KeepFrom, HashSet<Guid> Present, IReadOnlyList<RestorePointRange> Ranges)> _baselines = [];
    private readonly DateTimeOffset _keepFrom;
    private readonly DateTimeOffset _periodFrom;
    private readonly DateTimeOffset _now;

    public RetentionGate(IReadOnlyList<RestoreChainMember> members, IReadOnlyList<RetentionBackup> backups, DateTimeOffset keepFrom, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(backups);
        _backups = backups;
        _members = members.ToDictionary(member => member.ArtifactId, member => member with { IsRestorable = true });
        _artifactByReplica = backups.SelectMany(backup => backup.Copies.Select(copy => (copy.ReplicaId, backup.ArtifactId)))
            .ToDictionary(pair => pair.ReplicaId, pair => pair.ArtifactId);
        _now = now;
        _everyCopyReadable = backups.All(backup => backup.Copies.All(copy => copy.Readable));
        _periodFrom = keepFrom;
        var live = backups.Where(backup => backup.Copies.Any(copy => !copy.Committed)).ToArray();
        var newest = Newest(live.Where(backup => backup.Copies.Any(copy => copy.Readable && !copy.Committed))) ?? Newest(live);
        var newestAt = newest is null ? DateTimeOffset.MaxValue
            : _members.TryGetValue(newest.ArtifactId, out var member) ? member.ProvenThrough : newest.FinishedAt;
        _keepFrom = newestAt < keepFrom ? newestAt : keepFrom;
    }

    public IReadOnlySet<Guid> Witnesses(IReadOnlyCollection<Guid> requested)
    {
        var touched = requested.Where(_artifactByReplica.ContainsKey).Select(id => _artifactByReplica[id]).ToHashSet();
        var lost = touched.Where(_members.ContainsKey).Select(id => _members[id]).ToArray();
        return _backups.Where(backup => touched.Contains(backup.ArtifactId)
                || _members.TryGetValue(backup.ArtifactId, out var member) && lost.Any(gone => Rivals(gone, member)))
            .SelectMany(backup => backup.Copies).Where(copy => copy.Justifies && !requested.Contains(copy.ReplicaId))
            .Select(copy => copy.ReplicaId).ToHashSet();
    }

    public IReadOnlySet<Guid> Approve(IReadOnlyList<Guid> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var approved = new HashSet<Guid>();
        Approve(requested, approved);
        return approved;
    }

    private void Approve(IReadOnlyList<Guid> requested, HashSet<Guid> approved)
    {
        if (requested.Count == 0) return;
        if (Holds([.. approved, .. requested]))
        {
            approved.UnionWith(requested);
            return;
        }

        if (requested.Count == 1) return;
        var half = requested.Count / 2;
        Approve([.. requested.Take(half)], approved);
        Approve([.. requested.Skip(half)], approved);
    }

    private bool Holds(HashSet<Guid> removed) => Holds(removed, _ => true) && (_everyCopyReadable || Holds(removed, copy => copy.Readable));

    private bool Holds(HashSet<Guid> removed, Func<RetentionCopy, bool> view)
    {
        var existing = _backups.Where(backup => backup.Copies.Any(view)).ToArray();
        var unjustified = existing.Where(backup => !backup.Copies.Any(copy => view(copy) && copy.Justifies && !removed.Contains(copy.ReplicaId)))
            .ToArray();
        var lost = unjustified.Where(backup => backup.Copies.Any(copy => view(copy) && (copy.Committed || removed.Contains(copy.ReplicaId)))).ToArray();
        if (lost.Length == 0) return true;
        var automatic = lost.Where(backup => !RemovedByUser(backup, removed)).ToArray();
        if (Newest(existing.Where(backup => backup.Copies.Any(copy => view(copy) && !copy.Committed))) is { } newest && automatic.Contains(newest)) return false;
        if (automatic.Any(backup => backup.Unplaceable || IsPoint(backup.ArtifactId) && backup.FinishedAt > _periodFrom)) return false;
        var keepFrom = automatic.Length == 0 ? _periodFrom : _keepFrom;
        var lostIds = lost.Select(backup => backup.ArtifactId).ToHashSet();
        if (!lostIds.Any(_members.ContainsKey)) return true;
        var all = existing.Select(backup => backup.ArtifactId).ToHashSet();
        var unproven = unjustified.Select(backup => backup.ArtifactId).Where(id => !lostIds.Contains(id)).ToHashSet();
        return Unchanged(all, lostIds, keepFrom) && (unproven.Count == 0 || Unchanged([.. all.Except(unproven)], lostIds, keepFrom));
    }

    private static bool RemovedByUser(RetentionBackup backup, HashSet<Guid> removed) =>
        backup.Copies.Where(copy => copy.Committed || removed.Contains(copy.ReplicaId)).All(copy => copy.ByUser);

    private bool Unchanged(HashSet<Guid> present, HashSet<Guid> lost, DateTimeOffset keepFrom) =>
        Baseline(present, keepFrom).SequenceEqual(Coverage([.. present.Except(lost)], keepFrom));

    private IReadOnlyList<RestorePointRange> Baseline(HashSet<Guid> present, DateTimeOffset keepFrom)
    {
        foreach (var known in _baselines)
        {
            if (known.KeepFrom == keepFrom && known.Present.SetEquals(present)) return known.Ranges;
        }

        var ranges = Coverage(present, keepFrom);
        _baselines.Add((keepFrom, present, ranges));
        return ranges;
    }

    private IReadOnlyList<RestorePointRange> Coverage(HashSet<Guid> present, DateTimeOffset keepFrom) =>
        RetentionCoverage.Within([.. _members.Values.Where(member => present.Contains(member.ArtifactId))], keepFrom, _now);

    private bool IsPoint(Guid artifactId) => !_members.TryGetValue(artifactId, out var member) || member.IsCopyOnly;

    private static bool Rivals(RestoreChainMember lost, RestoreChainMember other) =>
        lost.DatabaseFamilyId == other.DatabaseFamilyId
        && (lost.BackupType != BackupTypes.TransactionLog && other.BackupType != BackupTypes.TransactionLog
            || other.FirstLsn <= lost.LastLsn && other.LastLsn >= lost.FirstLsn);

    private static RetentionBackup? Newest(IEnumerable<RetentionBackup> backups) =>
        backups.Where(backup => backup.Successful).OrderByDescending(backup => backup.FinishedAt).ThenByDescending(backup => backup.ArtifactId).FirstOrDefault();
}
