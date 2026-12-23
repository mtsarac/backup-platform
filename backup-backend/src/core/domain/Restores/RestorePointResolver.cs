using System.Text.Json.Serialization;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public sealed record RestoreChainMember
{
    public required Guid ArtifactId { get; init; }
    public required Guid ChainId { get; init; }
    public required Guid AnchorArtifactId { get; init; }
    public required string DatabaseName { get; init; }
    public required Guid DatabaseFamilyId { get; init; }
    public required string BackupType { get; init; }
    public required decimal FirstLsn { get; init; }
    public required decimal LastLsn { get; init; }
    public decimal? AnchorBaseLsn { get; init; }
    public decimal? DifferentialBaseLsn { get; init; }
    public required Guid RecoveryForkId { get; init; }
    public decimal? ForkPointLsn { get; init; }
    public required DateTimeOffset BackupFinishedAt { get; init; }
    public DateTimeOffset? LastValidRestoreTime { get; init; }
    public bool HasBulkLoggedData { get; init; }
    public bool IsCopyOnly { get; init; }
    public bool IsRestorable { get; init; } = true;
    public bool IsDownloadable { get; init; }
    public BackupChainAdmissionState AdmissionState { get; init; } = BackupChainAdmissionState.Active;
    public string? RecoveryModel { get; init; }
    public string? BrokenReason { get; init; }

    public DateTimeOffset ProvenThrough => ProvenEnd(BackupFinishedAt, LastValidRestoreTime);

    public static DateTimeOffset ProvenEnd(DateTimeOffset finishedAt, DateTimeOffset? lastValidRestoreTime) =>
        lastValidRestoreTime is { } valid && valid < finishedAt ? valid : finishedAt;
}

public enum RestorePointPathKind
{
    LogBacked = 1,
    DataOnly
}

public sealed record RestorePointMember(Guid ArtifactId, string BackupType, int Ordinal, DateTimeOffset At, decimal FirstLsn, decimal LastLsn,
    DateTimeOffset? LastValidRestoreTime, bool HasBulkLoggedData, string? RecoveryModel = null)
{
    public bool IsLog => BackupType == BackupTypes.TransactionLog;

    [JsonIgnore]
    public DateTimeOffset? BulkLoggedBackupAt { get; init; }
}

public sealed record RestorePoint(Guid ArtifactId, string BackupType, DateTimeOffset At);

public sealed record RestorePointExclusion(DateTimeOffset FromAt, DateTimeOffset ToAt, string Reason);

public sealed record RestorePointPath(Guid ChainId, Guid AnchorArtifactId, string DatabaseName, Guid DatabaseFamilyId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<RestorePointPathKind>))] RestorePointPathKind Kind,
    DateTimeOffset EarliestAt, DateTimeOffset LatestAt, bool LatestIsConservative, int MemberCount, string? BrokenReason,
    IReadOnlyList<RestorePointMember> Members, IReadOnlyList<RestorePoint> Points, IReadOnlyList<RestorePointExclusion> ExcludedRanges)
{
    [JsonIgnore]
    public IReadOnlyList<RestorePointRange> Ranges { get; init; } = [];
}

public sealed record RestorePointRange(DateTimeOffset EarliestAt, DateTimeOffset LatestAt);

public enum RestorePointTargetOutcome
{
    Covered = 1,
    Uncovered,
    NoPath
}

public sealed record RestorePointTargetResolution([property: JsonConverter(typeof(JsonStringEnumConverter<RestorePointTargetOutcome>))] RestorePointTargetOutcome Outcome,
    DateTimeOffset? RequestedAt, DateTimeOffset? EffectiveAt,
    Guid? ChainId, IReadOnlyList<RestorePointMember> Members, RestorePointRange? NearestBefore, RestorePointRange? NearestAfter, string? Reason)
{
    public bool IsCovered => Outcome == RestorePointTargetOutcome.Covered;
}

public sealed record RestorePointResolution(IReadOnlyList<RestorePointPath> Paths, RestorePointTargetResolution? Target, bool RestoreOnlyByDownload = false);

public static class RestorePointResolver
{
    public const string BulkLoggedReason = "bulk-logged";
    public const string FutureReason = "future";
    public const string BeforeCoverageReason = "before-coverage";
    public const string AfterCoverageReason = "after-coverage";
    public const string NoPathReason = "no-restorable-path";

    public static RestorePointResolution Resolve(IReadOnlyList<RestoreChainMember> members, DateTimeOffset? target, DateTimeOffset now, bool latest = false)
    {
        ArgumentNullException.ThrowIfNull(members);
        var paths = BuildPaths(members);
        return new(paths, (latest || target is not null) ? ResolveTarget(paths, target, now, latest) : null,
            !members.Any(member => member.IsRestorable) && members.Any(member => member.IsDownloadable));
    }

    public static IReadOnlyList<RestorePointPath> Paths(IReadOnlyList<RestoreChainMember> members) => BuildPaths(members);

    private sealed record Walk(RestoreChainMember Anchor, RestorePointPath Path, IReadOnlyDictionary<int, DateTimeOffset> Logs, IReadOnlyList<(int Index, RestorePointExclusion Range)> Exclusions);

    private static IReadOnlyList<RestorePointPath> BuildPaths(IReadOnlyList<RestoreChainMember> members)
    {
        var paths = new List<RestorePointPath>();
        foreach (var family in members.Where(member => member.DatabaseFamilyId != Guid.Empty).GroupBy(member => member.DatabaseFamilyId))
        {
            var ordered = family.OrderBy(member => member.BackupFinishedAt).ThenBy(member => member.LastLsn).ThenBy(member => member.FirstLsn).ThenBy(member => member.ArtifactId).ToArray();
            var lastDifferential = new Dictionary<decimal, int>();
            var broken = new Dictionary<Guid, string>();
            for (var index = 0; index < ordered.Length; index++)
            {
                var member = ordered[index];
                if (member.BackupType == BackupTypes.Differential && member.IsRestorable && member.DifferentialBaseLsn is { } baseLsn) lastDifferential[baseLsn] = index;
                if (member.AdmissionState == BackupChainAdmissionState.Broken && member.BrokenReason is { } reason) broken.TryAdd(member.ChainId, reason);
            }

            var first = paths.Count;
            Walk? newer = null;
            for (var index = ordered.Length - 1; index >= 0; index--)
            {
                var anchor = ordered[index];
                if (anchor.BackupType != BackupTypes.Full || anchor.IsCopyOnly || !anchor.IsRestorable) continue;
                newer = BuildPath(index, ordered, newer, lastDifferential, broken.GetValueOrDefault(anchor.ChainId));
                paths.Add(newer.Path);
            }
            paths.Reverse(first, paths.Count - first);
        }
        return [.. paths.OrderByDescending(path => path.EarliestAt).ThenByDescending(path => path.LatestAt)];
    }

    private static Walk BuildPath(int anchorIndex, RestoreChainMember[] ordered, Walk? newer, Dictionary<decimal, int> lastDifferential, string? broken)
    {
        var anchor = ordered[anchorIndex];
        var joined = new List<RestoreChainMember> { anchor };
        var points = new List<RestorePoint> { new(anchor.ArtifactId, anchor.BackupType, anchor.BackupFinishedAt) };
        var exclusions = new List<(int Index, RestorePointExclusion Range)>();
        var logs = new Dictionary<int, DateTimeOffset>();
        var lastPointAt = anchor.ProvenThrough;
        var coveredThroughLsn = anchor.LastLsn;
        var logChainEnded = false;
        var lastOwnDifferential = lastDifferential.GetValueOrDefault(anchor.FirstLsn, -1);
        var next = newer is not null && newer.Anchor.BackupFinishedAt > anchor.BackupFinishedAt ? newer : null;
        var mergeAfter = next is null ? lastOwnDifferential : Math.Max(lastOwnDifferential, lastDifferential.GetValueOrDefault(next.Anchor.FirstLsn, -1));
        var mergedAt = -1;
        var start = anchorIndex;
        while (start > 0 && ordered[start - 1].BackupFinishedAt == anchor.BackupFinishedAt) start--;
        for (var index = start; index < ordered.Length; index++)
        {
            if (logChainEnded && index > lastOwnDifferential) break;
            var member = ordered[index];
            if (index == anchorIndex || member.BackupType == BackupTypes.Full) continue;
            if (member.BackupType == BackupTypes.Differential)
            {
                if (!member.IsRestorable || member.DifferentialBaseLsn is null || member.DifferentialBaseLsn != anchor.FirstLsn) continue;
                points.Add(new(member.ArtifactId, member.BackupType, member.BackupFinishedAt));
                joined.Add(member);
                if (member.ProvenThrough > lastPointAt) lastPointAt = member.ProvenThrough;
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
                exclusions.Add((index, new(previous.ProvenThrough, member.ProvenThrough, BulkLoggedReason)));
            joined.Add(member);
            logs.Add(index, lastPointAt);
            coveredThroughLsn = member.LastLsn;
            if (next is not null && index > mergeAfter && next.Logs.TryGetValue(index, out var newerPointAt) && member.ProvenThrough >= newerPointAt)
            {
                mergedAt = index;
                break;
            }
        }
        var members = joined.Select((member, index) => new RestorePointMember(member.ArtifactId, member.BackupType, index + 1,
            member.ProvenThrough, member.FirstLsn, member.LastLsn, member.LastValidRestoreTime, member.HasBulkLoggedData, member.RecoveryModel)
        {
            BulkLoggedBackupAt = member.BackupType == BackupTypes.TransactionLog && member.HasBulkLoggedData ? member.BackupFinishedAt : null
        }).ToArray();
        var last = members[^1];
        var latest = last.At;
        var isLog = last.IsLog;
        var conservative = isLog && last.LastValidRestoreTime is null;
        (int Index, RestorePointExclusion Range)[] tail = [];
        DateTimeOffset? tailEnd = null;
        if (next is not null && mergedAt >= 0)
        {
            latest = next.Path.LatestAt;
            tailEnd = latest;
            conservative = next.Path.LatestIsConservative;
            tail = [.. next.Exclusions.Where(exclusion => exclusion.Index > mergedAt)];
            exclusions.AddRange(tail);
        }
        var visiblePoints = points.Where(point => point.At <= latest).ToArray();
        var excluded = exclusions.Select(exclusion => exclusion.Range).ToArray();
        var path = new RestorePointPath(anchor.ChainId, anchor.ArtifactId, anchor.DatabaseName, anchor.DatabaseFamilyId,
            isLog ? RestorePointPathKind.LogBacked : RestorePointPathKind.DataOnly,
            anchor.BackupFinishedAt, latest, conservative, members.Length, broken, members, visiblePoints, excluded)
        { Ranges = RangesOf(members, latest, excluded, tailEnd, [.. tail.Select(exclusion => exclusion.Range)]) };
        return new(anchor, path, logs, exclusions);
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

    public static IEnumerable<RestorePointRange> Segments(RestorePointPath path) => path.Ranges;

    private static RestorePointRange[] RangesOf(IReadOnlyList<RestorePointMember> members, DateTimeOffset latest,
        IReadOnlyList<RestorePointExclusion> exclusions, DateTimeOffset? tailEnd, IReadOnlyList<RestorePointExclusion> tailExclusions)
    {
        var ranges = new List<RestorePointRange>();
        var start = members[0].At;
        var end = start;
        var hasDifferential = false;
        foreach (var member in members.Skip(1))
        {
            if (member.IsLog)
            {
                end = member.At;
                continue;
            }
            hasDifferential = true;
            ranges.Add(new(start, end));
            start = member.At;
            end = member.At;
        }
        ranges.Add(new(start, latest));
        ranges = Without(ranges, exclusions);
        if (hasDifferential) ranges = Merged([.. ranges, .. AcrossDifferentials(members, tailEnd, tailExclusions)]);
        return [.. ranges.Where(range => range.EarliestAt <= range.LatestAt).Distinct()];
    }

    private static List<RestorePointRange> AcrossDifferentials(IReadOnlyList<RestorePointMember> members, DateTimeOffset? tailEnd,
        IReadOnlyList<RestorePointExclusion> tailExclusions)
    {
        var ranges = new List<RestorePointRange>();
        var start = members[0].At;
        var end = start;
        var covered = members[0].LastLsn;
        foreach (var log in members.Where(member => member.IsLog))
        {
            if (log.FirstLsn > covered)
            {
                ranges.Add(new(start, end));
                return ranges;
            }
            if (log.HasBulkLoggedData && log.At > end)
            {
                ranges.Add(new(start, end));
                start = log.At;
            }
            end = log.At;
            covered = Math.Max(covered, log.LastLsn);
        }
        ranges.AddRange(Without([new(start, tailEnd ?? end)], tailExclusions));
        return ranges;
    }

    private static List<RestorePointRange> Without(List<RestorePointRange> ranges, IReadOnlyList<RestorePointExclusion> exclusions)
    {
        foreach (var exclusion in exclusions)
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
        return ranges;
    }

    private static List<RestorePointRange> Merged(IEnumerable<RestorePointRange> ranges)
    {
        var merged = new List<RestorePointRange>();
        foreach (var range in ranges.Where(range => range.EarliestAt <= range.LatestAt).OrderBy(range => range.EarliestAt).ThenBy(range => range.LatestAt))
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
        return proven >= target ? result : MembersAcrossDifferentials(ordered, target);
    }

    private static List<RestorePointMember>? MembersAcrossDifferentials(IReadOnlyList<RestorePointMember> members, DateTimeOffset target)
    {
        var result = new List<RestorePointMember> { members[0] };
        var covered = members[0].LastLsn;
        var proven = members[0].At;
        foreach (var log in members.Where(member => member.IsLog))
        {
            if (log.FirstLsn > covered || proven > target || proven == target && log.At != target) break;
            if (result[^1].BulkLoggedBackupAt > target) return result;
            if (log.HasBulkLoggedData && proven < target && target < log.At) break;
            result.Add(log);
            covered = Math.Max(covered, log.LastLsn);
            proven = log.At;
        }
        return proven >= target ? result : null;
    }
}
