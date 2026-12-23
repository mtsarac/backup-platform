using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

internal static class ReferenceRestorePointResolver
{
    private const string BulkLoggedReason = RestorePointResolver.BulkLoggedReason;
    private const string FutureReason = RestorePointResolver.FutureReason;
    private const string BeforeCoverageReason = RestorePointResolver.BeforeCoverageReason;
    private const string AfterCoverageReason = RestorePointResolver.AfterCoverageReason;
    private const string NoPathReason = RestorePointResolver.NoPathReason;

    public static RestorePointResolution Resolve(IReadOnlyList<RestoreChainMember> members, DateTimeOffset? target, DateTimeOffset now, bool latest = false)
    {
        var paths = BuildPaths(members);
        return new(paths, (latest || target is not null) ? ResolveTarget(paths, target, now, latest) : null);
    }

    private static IReadOnlyList<RestorePointPath> BuildPaths(IReadOnlyList<RestoreChainMember> members)
    {
        var paths = new List<RestorePointPath>();
        foreach (var family in members.Where(member => member.DatabaseFamilyId != Guid.Empty).GroupBy(member => member.DatabaseFamilyId))
        {
            var ordered = family.OrderBy(member => member.BackupFinishedAt).ThenBy(member => member.LastLsn).ThenBy(member => member.FirstLsn).ThenBy(member => member.ArtifactId).ToArray();
            foreach (var anchor in ordered.Where(member => member.BackupType == BackupTypes.Full && !member.IsCopyOnly && member.IsRestorable))
            {
                if (BuildPath(anchor, ordered) is { } path) paths.Add(path);
            }
        }
        return [.. paths.OrderByDescending(path => path.EarliestAt).ThenByDescending(path => path.LatestAt)];
    }

    private static RestorePointPath? BuildPath(RestoreChainMember anchor, IReadOnlyList<RestoreChainMember> ordered)
    {
        var joined = new List<RestoreChainMember> { anchor };
        var points = new List<RestorePoint> { new(anchor.ArtifactId, anchor.BackupType, anchor.BackupFinishedAt) };
        var exclusions = new List<RestorePointExclusion>();
        var coveredThroughLsn = anchor.LastLsn;
        var logChainEnded = false;
        foreach (var member in ordered.Where(member => member.BackupFinishedAt >= anchor.BackupFinishedAt && member.ArtifactId != anchor.ArtifactId))
        {
            if (member.DatabaseFamilyId != anchor.DatabaseFamilyId) continue;
            if (member.BackupType == BackupTypes.Full) continue;
            if (member.BackupType == BackupTypes.Differential)
            {
                if (!member.IsRestorable || member.DifferentialBaseLsn is null || member.DifferentialBaseLsn != anchor.FirstLsn) continue;
                points.Add(new(member.ArtifactId, member.BackupType, member.BackupFinishedAt));
                joined.Add(member);
                if (member.LastLsn > coveredThroughLsn) coveredThroughLsn = member.LastLsn;
                logChainEnded = false;
                continue;
            }
            if (member.BackupType != BackupTypes.TransactionLog || logChainEnded || !member.IsRestorable) continue;
            if (member.RecoveryForkId != anchor.RecoveryForkId || member.FirstLsn > coveredThroughLsn)
            {
                logChainEnded = true;
                continue;
            }
            if (member.LastLsn <= coveredThroughLsn) continue;
            var previous = joined[^1];
            if (member.HasBulkLoggedData && member.ProvenThrough > previous.ProvenThrough)
                exclusions.Add(new(previous.ProvenThrough, member.ProvenThrough, BulkLoggedReason));
            joined.Add(member);
            coveredThroughLsn = member.LastLsn;
        }
        var members = joined.Select((member, index) => new RestorePointMember(member.ArtifactId, member.BackupType, index + 1,
            member.ProvenThrough, member.FirstLsn, member.LastLsn, member.LastValidRestoreTime, member.HasBulkLoggedData, member.RecoveryModel)
        {
            BulkLoggedBackupAt = member.BackupType == BackupTypes.TransactionLog && member.HasBulkLoggedData ? member.BackupFinishedAt : null
        }).ToArray();
        var last = members[^1];
        var latest = last.At;
        var visiblePoints = points.Where(point => point.At <= latest).ToArray();
        var broken = ordered.Where(member => member.ChainId == anchor.ChainId)
            .FirstOrDefault(member => member.AdmissionState == BackupChainAdmissionState.Broken && member.BrokenReason is not null)?.BrokenReason;
        return new(anchor.ChainId, anchor.ArtifactId, anchor.DatabaseName, anchor.DatabaseFamilyId,
            last.IsLog ? RestorePointPathKind.LogBacked : RestorePointPathKind.DataOnly,
            anchor.BackupFinishedAt, latest, last.IsLog && last.LastValidRestoreTime is null, members.Length, broken, members, visiblePoints, exclusions);
    }

    private static RestorePointTargetResolution ResolveTarget(IReadOnlyList<RestorePointPath> paths, DateTimeOffset? target, DateTimeOffset now, bool latest)
    {
        if (paths.Count == 0) return new(RestorePointTargetOutcome.NoPath, target, null, null, [], null, null, NoPathReason);
        if (latest)
        {
            var newest = paths.Where(path => path.LatestAt <= now).MaxBy(path => path.LatestAt);
            var members = newest is null ? null : MembersFor(newest, newest.LatestAt);
            return newest is null || members is null
                ? new(RestorePointTargetOutcome.Uncovered, null, null, null, [], null, null, FutureReason)
                : new(RestorePointTargetOutcome.Covered, null, newest.LatestAt, newest.ChainId, members, null, null, null);
        }

        var requested = target!.Value;
        if (requested <= now)
        {
            foreach (var path in paths)
            {
                if (MembersFor(path, requested) is not { } members) continue;
                return new(RestorePointTargetOutcome.Covered, requested, requested, path.ChainId, members, null, null, null);
            }
        }
        var segments = paths.SelectMany(Segments).Distinct().ToArray();
        var before = segments.Where(segment => segment.LatestAt <= requested).OrderByDescending(segment => segment.LatestAt).ThenByDescending(segment => segment.EarliestAt).FirstOrDefault();
        var after = segments.Where(segment => segment.EarliestAt >= requested).OrderBy(segment => segment.EarliestAt).ThenBy(segment => segment.LatestAt).FirstOrDefault();
        var reason = requested > now ? FutureReason
            : paths.Any(path => IsExcluded(path, requested)) ? BulkLoggedReason
            : before is null ? BeforeCoverageReason : AfterCoverageReason;
        return new(RestorePointTargetOutcome.Uncovered, requested, null, null, [], before, after, reason);
    }

    public static IEnumerable<RestorePointRange> Segments(RestorePointPath path)
    {
        var ranges = new List<RestorePointRange>();
        var start = path.Members[0].At;
        var end = start;
        foreach (var member in path.Members.Skip(1))
        {
            if (member.IsLog)
            {
                end = member.At;
                continue;
            }
            ranges.Add(new(start, end));
            start = member.At;
            end = member.At;
        }
        ranges.Add(new(start, end));
        foreach (var exclusion in path.ExcludedRanges)
        {
            var next = new List<RestorePointRange>();
            foreach (var range in ranges)
            {
                if (exclusion.ToAt <= range.EarliestAt || exclusion.FromAt >= range.LatestAt)
                {
                    next.Add(range);
                    continue;
                }
                next.Add(new(range.EarliestAt, exclusion.FromAt));
                next.Add(new(exclusion.ToAt, range.LatestAt));
            }
            ranges = next;
        }
        var kept = ranges.Where(range => range.EarliestAt <= range.LatestAt).ToList();
        if (path.Members.Skip(1).All(member => member.IsLog)) return kept.Distinct();
        var previous = path.Members[0].At;
        var opened = previous;
        foreach (var log in LogChain(path))
        {
            if (log.HasBulkLoggedData && log.At > previous)
            {
                kept.Add(new(opened, previous));
                opened = log.At;
            }
            previous = log.At;
        }
        kept.Add(new(opened, previous));
        var merged = new List<RestorePointRange>();
        foreach (var range in kept.Where(range => range.EarliestAt <= range.LatestAt).OrderBy(range => range.EarliestAt).ThenBy(range => range.LatestAt))
        {
            if (merged.Count > 0 && range.EarliestAt <= merged[^1].LatestAt)
                merged[^1] = merged[^1] with { LatestAt = range.LatestAt > merged[^1].LatestAt ? range.LatestAt : merged[^1].LatestAt };
            else merged.Add(range);
        }
        return merged;
    }

    private static bool IsExcluded(RestorePointPath path, DateTimeOffset at) =>
        path.ExcludedRanges.Any(range => at > range.FromAt && at < range.ToAt);

    private static IReadOnlyList<RestorePointMember>? MembersFor(RestorePointPath path, DateTimeOffset target)
    {
        if (IsExcluded(path, target)) return null;
        var ordered = path.Members;
        var anchor = ordered.LastOrDefault(member => !member.IsLog && member.At <= target);
        if (anchor is null) return null;
        var result = new List<RestorePointMember> { ordered[0] };
        if (anchor.Ordinal > 1) result.Add(anchor);
        var nextPoint = ordered.FirstOrDefault(member => !member.IsLog && member.Ordinal > anchor.Ordinal)?.Ordinal ?? int.MaxValue;
        var proven = anchor.At;
        foreach (var log in ordered.Where(member => member.IsLog && member.Ordinal > anchor.Ordinal && member.Ordinal < nextPoint))
        {
            if (proven > target || proven == target && log.At != target) break;
            if (result[^1].BulkLoggedBackupAt > target) return result;
            result.Add(log);
            proven = log.At;
        }
        if (proven >= target) return result;
        var chain = LogChain(path);
        var across = new List<RestorePointMember> { ordered[0] };
        var before = ordered[0].At;
        foreach (var log in chain)
        {
            if (before > target || before == target && log.At != target) break;
            if (across[^1].BulkLoggedBackupAt > target) return across;
            if (log.HasBulkLoggedData && before < target && target < log.At) break;
            across.Add(log);
            before = log.At;
        }
        return before >= target ? across : null;
    }

    private static List<RestorePointMember> LogChain(RestorePointPath path)
    {
        var chain = new List<RestorePointMember>();
        var covered = path.Members[0].LastLsn;
        foreach (var log in path.Members.Where(member => member.IsLog))
        {
            if (log.FirstLsn > covered) break;
            chain.Add(log);
            covered = Math.Max(covered, log.LastLsn);
        }
        return chain;
    }
}
