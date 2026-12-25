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
    public Guid RecoveryForkId { get; init; }

    [JsonIgnore]
    internal IReadOnlyList<RestorePointLeg> Legs { get; init; } = [];

    public required IReadOnlyList<RestorePointRange> Ranges { get; init; }
}

public sealed record RestorePointRange(DateTimeOffset EarliestAt, DateTimeOffset LatestAt);

internal sealed record RestorePointLeg(IReadOnlyList<RestorePointMember> Way, int Head);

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
        var answer = (latest || target is not null) ? ResolveTarget(paths, target, now, latest) : null;
        return new(
            [.. paths.Select(path => path with { Ranges = WholeRanges(path.Ranges), ExcludedRanges = WholeExclusions(path.ExcludedRanges) })],
            answer is null ? null : answer with { NearestBefore = WholeRange(answer.NearestBefore), NearestAfter = WholeRange(answer.NearestAfter) },
            paths.Count == 0 && members.Any(member => member.IsDownloadable));
    }

    private static DateTimeOffset CeilingSecond(DateTimeOffset value) =>
        value.Ticks % TimeSpan.TicksPerSecond == 0 ? value : new(value.UtcTicks + TimeSpan.TicksPerSecond - value.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private static DateTimeOffset FloorSecond(DateTimeOffset value) => new(value.UtcTicks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private static RestorePointRange? WholeRange(RestorePointRange? range)
    {
        if (range is null) return null;
        var from = CeilingSecond(range.EarliestAt);
        var to = FloorSecond(range.LatestAt);
        return from <= to ? new(from, to) : null;
    }

    private static IReadOnlyList<RestorePointRange> WholeRanges(IEnumerable<RestorePointRange> ranges) =>
        [.. ranges.Select(WholeRange).OfType<RestorePointRange>()];

    private static IReadOnlyList<RestorePointExclusion> WholeExclusions(IEnumerable<RestorePointExclusion> exclusions)
    {
        var result = new List<RestorePointExclusion>();
        foreach (var gap in exclusions)
            if (WholeRange(new RestorePointRange(gap.FromAt, gap.ToAt)) is { } whole)
                result.Add(gap with { FromAt = whole.EarliestAt, ToAt = whole.LatestAt });
        return result;
    }

    public static IReadOnlyList<RestorePointPath> Paths(IReadOnlyList<RestoreChainMember> members) => BuildPaths(members);

    public static IEnumerable<Guid> WayTo(IReadOnlyList<RestorePointPath> paths, Guid artifactId)
    {
        foreach (var way in paths.SelectMany(path => path.Legs).Select(leg => leg.Way))
        {
            for (var index = 0; index < way.Count; index++)
                if (way[index].ArtifactId == artifactId) return way.Take(index + 1).Select(member => member.ArtifactId);
        }
        return [];
    }

    private sealed record FullLeg(DateTimeOffset AnchorFinishedAt, IReadOnlySet<int> ReachedAt, IReadOnlyList<RestorePointRange> Ranges,
        IReadOnlyList<RestorePointExclusion> Gaps, bool LatestIsConservative);

    private sealed record Built(RestorePointLeg Leg, IReadOnlyList<int> Indexes, List<RestorePointRange> Ranges, List<RestorePointExclusion> Gaps,
        HashSet<int> ReachedAt, FullLeg? Tail);

    private sealed class Family(RestoreChainMember[] ordered)
    {
        private readonly RestorePointMember?[] _points = new RestorePointMember?[ordered.Length];
        private readonly ILookup<decimal, int> _differentials = Enumerable.Range(0, ordered.Length)
            .Where(index => ordered[index] is { BackupType: BackupTypes.Differential, IsRestorable: true, DifferentialBaseLsn: not null })
            .ToLookup(index => ordered[index].DifferentialBaseLsn!.Value);
        private readonly Dictionary<Guid, FullLeg> _newer = [];

        public RestorePointPath Path(int anchorIndex, string? broken)
        {
            var anchor = ordered[anchorIndex];
            var start = anchorIndex;
            while (start > 0 && ordered[start - 1].BackupFinishedAt == anchor.BackupFinishedAt) start--;

            var differentials = _differentials[anchor.FirstLsn].Where(index => index >= start).Reverse().ToArray();
            var legs = differentials.Select(index => Leg(anchorIndex, index, start)).ToList();
            var full = Leg(anchorIndex, null, start);
            legs.Add(full);

            var indexes = new SortedSet<int>(legs.SelectMany(leg => leg.Indexes));
            indexes.Remove(anchorIndex);
            var members = indexes.Prepend(anchorIndex).Select((index, position) => Point(index, anchorIndex) with { Ordinal = position + 1 }).ToArray();
            var ranges = Merged(legs.SelectMany(leg => leg.Ranges));
            var latest = ranges[^1].LatestAt;
            var conservative = members.LastOrDefault(member => member.At == latest) is { } last
                ? last is { IsLog: true, LastValidRestoreTime: null }
                : legs.Any(leg => leg.Tail is { LatestIsConservative: true });
            var points = differentials.Reverse().Prepend(anchorIndex)
                .Select(index => new RestorePoint(ordered[index].ArtifactId, ordered[index].BackupType, ordered[index].BackupFinishedAt))
                .Where(point => point.At <= latest).ToArray();

            _newer[anchor.RecoveryForkId] = new(anchor.BackupFinishedAt, full.ReachedAt, Merged(full.Ranges), full.Gaps, conservative);
            return new RestorePointPath(anchor.ChainId, anchor.ArtifactId, anchor.DatabaseName, anchor.DatabaseFamilyId,
                members[^1].IsLog ? RestorePointPathKind.LogBacked : RestorePointPathKind.DataOnly,
                anchor.BackupFinishedAt, latest, conservative, members.Length, broken, members, points,
                Outside(legs.SelectMany(leg => leg.Gaps).Distinct(), ranges))
            { Ranges = ranges, RecoveryForkId = anchor.RecoveryForkId, Legs = [.. legs.Select(leg => leg.Leg)] };
        }

        private Built Leg(int anchorIndex, int? differential, int start)
        {
            var anchor = ordered[anchorIndex];
            var way = new List<RestorePointMember> { Point(anchorIndex, anchorIndex) };
            var indexes = new List<int> { anchorIndex };
            var gaps = new List<RestorePointExclusion>();
            var reachedAt = new HashSet<int>();
            var covered = anchor.LastLsn;
            var reached = anchor.BackupFinishedAt;
            var fork = anchor.RecoveryForkId;
            if (differential is { } chosen)
            {
                var member = ordered[chosen];
                way.Add(Point(chosen, anchorIndex));
                indexes.Add(chosen);
                fork = member.RecoveryForkId;
                if (member.LastLsn > covered) covered = member.LastLsn;
                if (member.ProvenThrough > reached) reached = member.ProvenThrough;
            }
            var head = way.Count;
            var newer = _newer.GetValueOrDefault(fork) is { } candidate && candidate.AnchorFinishedAt > anchor.BackupFinishedAt ? candidate : null;
            FullLeg? tail = null;
            for (var index = start; index < ordered.Length; index++)
            {
                var log = ordered[index];
                if (log.BackupType != BackupTypes.TransactionLog || !log.IsRestorable || log.RecoveryForkId != fork
                    || log.FirstLsn > covered || log.LastLsn <= covered) continue;
                way.Add(Point(index, anchorIndex));
                indexes.Add(index);
                covered = log.LastLsn;
                if (CeilingSecond(log.ProvenThrough) < CeilingSecond(reached)) continue;
                if (log.HasBulkLoggedData && log.ProvenThrough > reached) gaps.Add(new(reached, log.ProvenThrough, BulkLoggedReason));
                if (log.ProvenThrough > reached) reached = log.ProvenThrough;
                reachedAt.Add(index);
                if (newer is null || !newer.ReachedAt.Contains(index)) continue;
                tail = newer;
                break;
            }

            var leg = new RestorePointLeg(way, head);
            var ranges = Steps(leg).Select(step => new RestorePointRange(step.From, step.To)).ToList();
            if (tail is not null)
            {
                ranges.AddRange(tail.Ranges.Where(range => range.LatestAt >= reached)
                    .Select(range => range.EarliestAt < reached ? range with { EarliestAt = reached } : range));
                gaps.AddRange(tail.Gaps.Where(gap => gap.FromAt >= reached));
            }
            return new(leg, indexes, ranges, gaps, reachedAt, tail);
        }

        private RestorePointMember Point(int index, int anchorIndex)
        {
            var member = ordered[index];
            var point = _points[index] ??= new RestorePointMember(member.ArtifactId, member.BackupType, 0, member.ProvenThrough,
                member.FirstLsn, member.LastLsn, member.LastValidRestoreTime, member.HasBulkLoggedData, member.RecoveryModel)
            {
                BulkLoggedBackupAt = member.BackupType == BackupTypes.TransactionLog && member.HasBulkLoggedData ? member.BackupFinishedAt : null
            };
            return index == anchorIndex ? point with { At = member.BackupFinishedAt } : point;
        }
    }

    private static IReadOnlyList<RestorePointPath> BuildPaths(IReadOnlyList<RestoreChainMember> members)
    {
        var paths = new List<RestorePointPath>();
        foreach (var group in members.Where(member => member.DatabaseFamilyId != Guid.Empty).GroupBy(member => member.DatabaseFamilyId))
        {
            var ordered = group.OrderBy(member => CeilingSecond(member.BackupFinishedAt)).ThenBy(member => member.LastLsn).ThenBy(member => member.FirstLsn).ThenBy(member => member.ArtifactId).ToArray();
            var broken = new Dictionary<Guid, string>();
            foreach (var member in ordered)
                if (member.AdmissionState == BackupChainAdmissionState.Broken && member.BrokenReason is { } reason) broken.TryAdd(member.ChainId, reason);

            var family = new Family(ordered);
            var first = paths.Count;
            for (var index = ordered.Length - 1; index >= 0; index--)
            {
                var anchor = ordered[index];
                if (anchor.BackupType != BackupTypes.Full || anchor.IsCopyOnly || !anchor.IsRestorable) continue;
                paths.Add(family.Path(index, broken.GetValueOrDefault(anchor.ChainId)));
            }
            paths.Reverse(first, paths.Count - first);
        }
        return [.. paths.OrderByDescending(path => path.EarliestAt).ThenByDescending(path => path.LatestAt)];
    }

    private static RestorePointExclusion[] Outside(IEnumerable<RestorePointExclusion> gaps, IReadOnlyList<RestorePointRange> ranges)
    {
        var excluded = new List<RestorePointExclusion>();
        foreach (var gap in gaps)
        {
            var from = gap.FromAt;
            foreach (var range in ranges)
            {
                if (range.LatestAt <= from || range.EarliestAt >= gap.ToAt) continue;
                if (range.EarliestAt > from) excluded.Add(gap with { FromAt = from, ToAt = range.EarliestAt });
                from = range.LatestAt;
            }
            if (from < gap.ToAt) excluded.Add(gap with { FromAt = from });
        }
        return [.. excluded.Distinct()];
    }

    private static RestorePointTargetResolution ResolveTarget(IReadOnlyList<RestorePointPath> paths, DateTimeOffset? target, DateTimeOffset now, bool latest)
    {
        if (paths.Count == 0) return new(RestorePointTargetOutcome.NoPath, target, null, null, [], null, null, NoPathReason);
        if (latest)
        {
            foreach (var path in paths.OrderByDescending(path => path.LatestAt))
            {
                if (MembersFor(path, path.LatestAt) is { } members)
                    return new(RestorePointTargetOutcome.Covered, null, path.LatestAt, path.ChainId, members, null, null, null);
            }
            return new(RestorePointTargetOutcome.Uncovered, null, null, null, [], null, null, NoPathReason);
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
        foreach (var leg in path.Legs)
        {
            foreach (var step in Steps(leg))
            {
                if (target < step.From || target > step.To) continue;
                var way = leg.Way;
                var count = step.Count;
                while (count < way.Count && way[count].At <= target && CeilingSecond(way[count].At) >= CeilingSecond(way[count - 1].At) && !(way[count - 1].BulkLoggedBackupAt > target)) count++;
                return [.. way.Take(count).Select((member, index) => member with { Ordinal = index + 1 })];
            }
        }
        return null;
    }

    private readonly record struct Step(DateTimeOffset From, DateTimeOffset To, int Count);

    private static IEnumerable<Step> Steps(RestorePointLeg leg)
    {
        var (way, head) = leg;
        var reached = way[0].At;
        for (var index = 1; index < head; index++)
            if (way[index].At > reached) reached = way[index].At;
        yield return new(reached, reached, head);
        for (var index = head; index < way.Count; index++)
        {
            var log = way[index];
            if (log.At <= reached) continue;
            if (log.HasBulkLoggedData)
                yield return new(log.At, log.At, index);
            else if (way[index - 1].BulkLoggedBackupAt is { } finished && finished > reached)
            {
                if (finished < log.At) yield return new(finished, log.At, index + 1);
                yield return new(reached, finished < log.At ? finished : log.At, index);
            }
            else
                yield return new(reached, log.At, index + 1);
            reached = log.At;
        }
    }
}
