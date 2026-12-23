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
    public BackupChainAdmissionState AdmissionState { get; init; } = BackupChainAdmissionState.Active;
    public string? RecoveryModel { get; init; }
    public string? BrokenReason { get; init; }

    public DateTimeOffset ProvenThrough => LastValidRestoreTime is { } valid && valid < BackupFinishedAt ? valid : BackupFinishedAt;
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
}

public sealed record RestorePoint(Guid ArtifactId, string BackupType, DateTimeOffset At);

public sealed record RestorePointExclusion(DateTimeOffset FromAt, DateTimeOffset ToAt, string Reason);

public sealed record RestorePointPath(Guid ChainId, Guid AnchorArtifactId, string DatabaseName, Guid DatabaseFamilyId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<RestorePointPathKind>))] RestorePointPathKind Kind,
    DateTimeOffset EarliestAt, DateTimeOffset LatestAt, bool LatestIsConservative, int MemberCount, string? BrokenReason,
    IReadOnlyList<RestorePointMember> Members, IReadOnlyList<RestorePoint> Points, IReadOnlyList<RestorePointExclusion> ExcludedRanges);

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

public sealed record RestorePointResolution(IReadOnlyList<RestorePointPath> Paths, RestorePointTargetResolution? Target);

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
        return new(paths, (latest || target is not null) ? ResolveTarget(paths, target, now, latest) : null);
    }

    public static IReadOnlyList<RestorePointPath> Paths(IReadOnlyList<RestoreChainMember> members) => BuildPaths(members);

    private static IReadOnlyList<RestorePointPath> BuildPaths(IReadOnlyList<RestoreChainMember> members)
    {
        var paths = new List<RestorePointPath>();
        foreach (var family in members.Where(member => member.DatabaseFamilyId != Guid.Empty).GroupBy(member => member.DatabaseFamilyId))
        {
            var ordered = family.OrderBy(member => member.BackupFinishedAt).ThenBy(member => member.LastLsn).ThenBy(member => member.ArtifactId).ToArray();
            foreach (var anchor in ordered.Where(member => member.BackupType == BackupTypes.Full && !member.IsCopyOnly && member.IsRestorable))
            {
                if (BuildPath(anchor, ordered) is { } path) paths.Add(path);
            }
        }
        return [.. paths.OrderByDescending(path => path.EarliestAt).ThenByDescending(path => path.LatestAt)];
    }

    public static bool Follows(RestoreChainMember anchor, RestoreChainMember member)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(member);
        return member.BackupFinishedAt >= anchor.BackupFinishedAt || member.BackupType == BackupTypes.TransactionLog
            && member.RecoveryForkId == anchor.RecoveryForkId && member.LastLsn > anchor.LastLsn;
    }

    private static RestorePointPath? BuildPath(RestoreChainMember anchor, IReadOnlyList<RestoreChainMember> ordered)
    {
        var joined = new List<RestoreChainMember> { anchor };
        var points = new List<RestorePoint> { new(anchor.ArtifactId, anchor.BackupType, anchor.BackupFinishedAt) };
        var exclusions = new List<RestorePointExclusion>();
        var coveredThroughLsn = anchor.LastLsn;
        var logChainEnded = false;
        foreach (var member in ordered.Where(member => member.ArtifactId != anchor.ArtifactId && Follows(anchor, member)))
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
            if (member.BackupFinishedAt < anchor.BackupFinishedAt && member.FirstLsn > coveredThroughLsn) continue;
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
            member.ProvenThrough, member.FirstLsn, member.LastLsn, member.LastValidRestoreTime, member.HasBulkLoggedData, member.RecoveryModel)).ToArray();
        var last = members[^1];
        var latest = members.Max(member => member.At);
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
                if (member.At > end) end = member.At;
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
        return ranges.Where(range => range.EarliestAt <= range.LatestAt).Distinct();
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
            if (proven >= target) break;
            result.Add(log);
            if (log.At > proven) proven = log.At;
        }
        return proven >= target ? result : null;
    }
}
