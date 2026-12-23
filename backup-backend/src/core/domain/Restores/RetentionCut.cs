using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public sealed record RetentionCopy(Guid ReplicaId, bool Evidence, bool Going, string? AgentDestination = null, bool CurrentDestination = true);

public sealed record RetentionBackup(Guid ArtifactId, string Database, Guid? FamilyId, string BackupType, DateTimeOffset FinishedAt,
    DateTimeOffset ProvenThrough, bool Successful, IReadOnlyList<RetentionCopy> Copies);

public sealed class RetentionCut(IReadOnlyList<RetentionBackup> backups, IReadOnlyList<RestoreChainMember> members, string currentDatabase,
    Func<RetentionCopy, Task<bool>> isConfirmed)
{
    private sealed record Witness(RetentionBackup Backup, bool Backend, IReadOnlySet<string> AgentDestinations);

    private readonly RetentionBackup[] _newestFirst = [.. backups.OrderByDescending(backup => backup.FinishedAt).ThenByDescending(backup => backup.ArtifactId)];

    public async Task<IReadOnlySet<Guid>> ExpiredAsync(DateTimeOffset dueBefore)
    {
        var expired = new HashSet<Guid>();
        if (!_newestFirst.Any(backup => backup.FinishedAt < dueBefore)) return expired;
        if (await NewestConfirmedAsync(_newestFirst) is not { } newest) return expired;
        var current = _newestFirst.Where(IsCurrent).ToArray();
        var newestCurrent = await NewestConfirmedAsync(current);
        var cutoff = newest.Backup.ProvenThrough < dueBefore ? newest.Backup.ProvenThrough : dueBefore;
        Guid?[] kept = [newest.Backup.ArtifactId, newestCurrent?.Backup.ArtifactId];

        foreach (var stream in _newestFirst.GroupBy(backup => (backup.FamilyId, Database: backup.FamilyId is null ? backup.Database.ToUpperInvariant() : null)))
        {
            var holdsKept = stream.Any(backup => kept.Contains(backup.ArtifactId));
            var stillInJob = holdsKept || stream.Any(IsCurrent);
            if (newestCurrent is null && stream.Any(IsCurrent)) continue;
            Witness? witness = newest;
            IEnumerable<RetentionBackup> older;
            if (stream.Key.FamilyId is { } family)
            {
                if (holdsKept || stream.Any(backup => backup.FinishedAt >= cutoff))
                {
                    witness = await AnchorAsync(family, stream, cutoff);
                    older = stream.Where(backup => backup.FinishedAt < witness?.Backup.FinishedAt);
                }
                else older = stream;
            }
            else if (stillInJob)
            {
                witness = await NewestConfirmedAsync(stream);
                older = stream.Where(backup => backup.FinishedAt < cutoff && backup.FinishedAt < witness?.Backup.FinishedAt);
            }
            else older = stream.Where(backup => backup.FinishedAt < cutoff);

            if (witness is null) continue;
            expired.UnionWith(older.Where(backup => !kept.Contains(backup.ArtifactId))
                .SelectMany(backup => backup.Copies)
                .Where(copy => copy.AgentDestination is { } destination
                    ? witness.AgentDestinations.Contains(destination) || witness.Backend && copy.CurrentDestination
                    : witness.Backend)
                .Select(copy => copy.ReplicaId));
        }

        return expired;
    }

    public async Task<bool> IsNeededByLaterBackupAsync(Guid artifactId)
    {
        if (_newestFirst.FirstOrDefault(backup => backup.ArtifactId == artifactId) is not { FamilyId: { } family } target) return false;
        foreach (var later in _newestFirst.Reverse().Where(backup => backup.FamilyId == family && backup.FinishedAt > target.FinishedAt))
        {
            if (later.BackupType != BackupTypes.Full)
            {
                if (later.Copies.Any(copy => !copy.Going)) return true;
            }
            else if (await ConfirmAsync(later) is not null) return false;
        }
        return false;
    }

    private bool IsCurrent(RetentionBackup backup) => string.Equals(backup.Database, currentDatabase, StringComparison.OrdinalIgnoreCase);

    private async Task<Witness?> NewestConfirmedAsync(IEnumerable<RetentionBackup> newestFirst)
    {
        foreach (var backup in newestFirst.Where(backup => backup.Successful))
        {
            if (await ConfirmAsync(backup) is { } witness) return witness;
        }
        return null;
    }

    private async Task<Witness?> ConfirmAsync(RetentionBackup backup)
    {
        foreach (var copy in backup.Copies.Where(copy => copy.Evidence && copy.AgentDestination is null))
        {
            if (await isConfirmed(copy)) return new(backup, true, new HashSet<string>());
        }
        var destinations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var copy in backup.Copies.Where(copy => copy.Evidence && copy.AgentDestination is not null))
        {
            if (await isConfirmed(copy)) destinations.Add(copy.AgentDestination!);
        }
        return destinations.Count == 0 ? null : new(backup, false, destinations);
    }

    private async Task<Witness?> AnchorAsync(Guid family, IEnumerable<RetentionBackup> newestFirst, DateTimeOffset cutoff)
    {
        var chain = members.Where(member => member.DatabaseFamilyId == family).ToArray();
        var all = RangesByFork(chain, cutoff);
        foreach (var full in newestFirst.Where(backup => backup.BackupType == BackupTypes.Full && backup.FinishedAt <= cutoff))
        {
            if (await ConfirmAsync(full) is not { } witness) continue;
            var remaining = RangesByFork([.. chain.Where(member => member.BackupFinishedAt >= full.FinishedAt)], cutoff);
            if (all.All(fork => remaining.TryGetValue(fork.Key, out var ranges) && ranges.SequenceEqual(fork.Value))) return witness;
        }
        return null;
    }

    private static Dictionary<Guid, List<RestorePointRange>> RangesByFork(IReadOnlyList<RestoreChainMember> chain, DateTimeOffset cutoff)
    {
        var forks = chain.ToDictionary(member => member.ArtifactId, member => member.RecoveryForkId);
        return RestorePointResolver.Paths(chain)
            .GroupBy(path => forks[path.Members[0].ArtifactId])
            .Select(fork => (fork.Key, Ranges: Merge(fork.SelectMany(RestorePointResolver.Segments)
                .Where(range => range.LatestAt >= cutoff)
                .Select(range => range.EarliestAt < cutoff ? range with { EarliestAt = cutoff } : range))))
            .Where(fork => fork.Ranges.Count > 0)
            .ToDictionary(fork => fork.Key, fork => fork.Ranges);
    }

    private static List<RestorePointRange> Merge(IEnumerable<RestorePointRange> ranges)
    {
        var merged = new List<RestorePointRange>();
        foreach (var range in ranges.OrderBy(range => range.EarliestAt).ThenBy(range => range.LatestAt))
        {
            if (merged.Count > 0 && range.EarliestAt <= merged[^1].LatestAt)
            {
                if (range.LatestAt > merged[^1].LatestAt) merged[^1] = merged[^1] with { LatestAt = range.LatestAt };
                continue;
            }
            merged.Add(range);
        }
        return merged;
    }
}
