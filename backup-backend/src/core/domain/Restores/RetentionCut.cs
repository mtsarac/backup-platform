using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public sealed record RetentionCopy(Guid ReplicaId, bool Evidence, bool Going, string? AgentDestination = null, bool CurrentDestination = true);

public sealed record RetentionBackup(Guid ArtifactId, string Database, Guid? FamilyId, string BackupType, DateTimeOffset FinishedAt,
    DateTimeOffset ProvenThrough, bool Successful, IReadOnlyList<RetentionCopy> Copies, Guid ForkId = default, decimal FirstLsn = 0, decimal LastLsn = 0,
    decimal? DifferentialBaseLsn = null, bool KeptByCustomer = false, bool Complete = false);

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
        var newestComplete = await NewestConfirmedAsync(_newestFirst.Where(backup => backup.Successful && backup.Complete));
        var neededByKept = RestorePathsOfKept();
        var cutoff = newest.Backup.ProvenThrough < dueBefore ? newest.Backup.ProvenThrough : dueBefore;
        Guid?[] kept = [newest.Backup.ArtifactId, newestCurrent?.Backup.ArtifactId, newestComplete?.Backup.ArtifactId];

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
            expired.UnionWith(older.Where(backup => !kept.Contains(backup.ArtifactId) && !neededByKept.Contains(backup.ArtifactId))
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
        var fork = _newestFirst.Where(backup => backup.FamilyId == family && backup.ForkId == target.ForkId && backup.ArtifactId != artifactId).ToArray();
        if (target.BackupType == BackupTypes.Full && _newestFirst.Any(backup => backup.FamilyId == family && backup.BackupType == BackupTypes.Differential
                && backup.DifferentialBaseLsn == target.FirstLsn && StillExists(backup))) return true;
        foreach (var later in fork.Where(backup => backup.FinishedAt > target.FinishedAt || backup.FinishedAt == target.FinishedAt && backup.LastLsn > target.LastLsn)
                     .OrderBy(backup => backup.FinishedAt).ThenBy(backup => backup.LastLsn))
        {
            if (later.BackupType != BackupTypes.Full)
            {
                if (StillExists(later)) return true;
            }
            else if (later.LastLsn >= target.LastLsn && await ConfirmAsync(later) is not null) return false;
        }
        return false;
    }

    private static bool StillExists(RetentionBackup backup) => backup.Copies.Any(copy => !copy.Going);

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
        RestoreChainMember[][] views = [.. Chains(family, newestFirst).SelectMany(all => all.GroupBy(member => member.RecoveryForkId).Select(fork => fork.ToArray()).Prepend(all))];
        var promised = views.Select(view => Ranges(view, cutoff)).ToArray();
        foreach (var full in newestFirst.Where(backup => backup.BackupType == BackupTypes.Full && backup.FinishedAt <= cutoff))
        {
            if (HasCrossingLog(full, newestFirst) || NeedsOlderBase(full, newestFirst) || await ConfirmAsync(full) is not { } witness) continue;
            if (views.Select((view, index) => Ranges([.. view.Where(member => member.BackupFinishedAt >= full.FinishedAt)], cutoff).SequenceEqual(promised[index])).All(same => same))
                return witness;
        }
        return null;
    }

    private RestoreChainMember[][] Chains(Guid family, IEnumerable<RetentionBackup> stream)
    {
        var chain = members.Where(member => member.DatabaseFamilyId == family).ToArray();
        var present = stream.Where(StillExists).Select(backup => backup.ArtifactId).ToHashSet();
        var potential = chain.Select(member => !member.IsRestorable && present.Contains(member.ArtifactId) ? member with { IsRestorable = true } : member).ToArray();
        return potential.SequenceEqual(chain) ? [chain] : [chain, potential];
    }

    private HashSet<Guid> RestorePathsOfKept()
    {
        var needed = new HashSet<Guid>();
        foreach (var stream in _newestFirst.Where(backup => backup.FamilyId is not null).GroupBy(backup => backup.FamilyId!.Value))
        {
            var keptIds = stream.Where(backup => backup.KeptByCustomer && StillExists(backup)).Select(backup => backup.ArtifactId).ToArray();
            if (keptIds.Length == 0) continue;
            foreach (var chain in Chains(stream.Key, stream))
            {
                var paths = RestorePointResolver.Paths(chain);
                foreach (var keptId in keptIds) needed.UnionWith(RestorePointResolver.WayTo(paths, keptId));
            }
        }
        return needed;
    }

    private static bool HasCrossingLog(RetentionBackup full, IEnumerable<RetentionBackup> stream) =>
        stream.Any(backup => backup.BackupType == BackupTypes.TransactionLog && backup.ForkId == full.ForkId && backup.FinishedAt < full.FinishedAt
            && backup.LastLsn > full.LastLsn && StillExists(backup));

    private static bool NeedsOlderBase(RetentionBackup anchor, IEnumerable<RetentionBackup> stream)
    {
        var fulls = stream.Where(backup => backup.BackupType == BackupTypes.Full).ToLookup(backup => backup.FinishedAt >= anchor.FinishedAt, backup => backup.FirstLsn);
        var kept = fulls[true].ToHashSet();
        var older = fulls[false].ToHashSet();
        return stream.Any(backup => backup.BackupType == BackupTypes.Differential && backup.FinishedAt >= anchor.FinishedAt && StillExists(backup)
            && backup.DifferentialBaseLsn is { } baseLsn && older.Contains(baseLsn) && !kept.Contains(baseLsn));
    }

    private static List<RestorePointRange> Ranges(IReadOnlyList<RestoreChainMember> view, DateTimeOffset cutoff) =>
        Merge(RestorePointResolver.Paths(view).SelectMany(RestorePointResolver.Segments)
            .Where(range => range.LatestAt >= cutoff)
            .Select(range => range.EarliestAt < cutoff ? range with { EarliestAt = cutoff } : range));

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
