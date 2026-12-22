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
    public string? BrokenReason { get; init; }

    public DateTimeOffset ProvenThrough => LastValidRestoreTime is { } valid && valid < BackupFinishedAt ? valid : BackupFinishedAt;
}

public enum RestorePointPathKind
{
    LogBacked = 1,
    DataOnly
}

public sealed record RestorePointMember(Guid ArtifactId, string BackupType, int Ordinal, DateTimeOffset At, decimal FirstLsn, decimal LastLsn,
    DateTimeOffset? LastValidRestoreTime, bool HasBulkLoggedData)
{
    public bool IsLog => BackupType == BackupTypes.TransactionLog;
}

public sealed record RestorePoint(Guid ArtifactId, string BackupType, DateTimeOffset At);

public sealed record RestorePointPath(Guid ChainId, Guid AnchorArtifactId, string DatabaseName, Guid DatabaseFamilyId,
    [property: JsonConverter(typeof(JsonStringEnumConverter<RestorePointPathKind>))] RestorePointPathKind Kind,
    DateTimeOffset EarliestAt, DateTimeOffset LatestAt, bool LatestIsConservative, int MemberCount, string? BrokenReason,
    IReadOnlyList<RestorePointMember> Members, IReadOnlyList<RestorePoint> Points);

public sealed record RestorePointRange(DateTimeOffset EarliestAt, DateTimeOffset LatestAt);

public enum RestorePointTargetOutcome
{
    Covered = 1,
    Uncovered,
    NoPath
}

public sealed record RestorePointTargetResolution([property: JsonConverter(typeof(JsonStringEnumConverter<RestorePointTargetOutcome>))] RestorePointTargetOutcome Outcome,
    DateTimeOffset RequestedAt, DateTimeOffset? EffectiveAt,
    Guid? ChainId, IReadOnlyList<RestorePointMember> Members, RestorePointRange? NearestBefore, RestorePointRange? NearestAfter, string? Reason)
{
    public bool IsCovered => Outcome == RestorePointTargetOutcome.Covered;
}

public sealed record RestorePointResolution(IReadOnlyList<RestorePointPath> Paths, RestorePointTargetResolution? Target);

public static class RestorePointResolver
{
    public static RestorePointResolution Resolve(IReadOnlyList<RestoreChainMember> members, DateTimeOffset? target, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(members);
        var paths = BuildPaths(members);
        return new(paths, target is { } requested ? ResolveTarget(paths, requested, now) : null);
    }

    private static IReadOnlyList<RestorePointPath> BuildPaths(IReadOnlyList<RestoreChainMember> members)
    {
        var paths = new List<RestorePointPath>();
        foreach (var family in members.Where(member => member.DatabaseFamilyId != Guid.Empty).GroupBy(member => member.DatabaseFamilyId))
        {
            var ordered = family.OrderBy(member => member.BackupFinishedAt).ThenBy(member => member.ArtifactId).ToArray();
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
        var coveredThroughLsn = anchor.LastLsn;
        foreach (var member in ordered.Where(member => member.BackupFinishedAt >= anchor.BackupFinishedAt && member.ArtifactId != anchor.ArtifactId))
        {
            if (member.DatabaseFamilyId != anchor.DatabaseFamilyId) continue;
            if (member.BackupType == BackupTypes.Full) continue;
            if (member.BackupType == BackupTypes.Differential)
            {
                if (!member.IsRestorable || member.DifferentialBaseLsn is null || member.DifferentialBaseLsn != anchor.FirstLsn) continue;
                points.Add(new(member.ArtifactId, member.BackupType, member.BackupFinishedAt));
                joined.Add(member);
                coveredThroughLsn = member.LastLsn;
                continue;
            }
            if (member.BackupType != BackupTypes.TransactionLog) continue;
            if (!member.IsRestorable || member.RecoveryForkId != anchor.RecoveryForkId || member.FirstLsn > coveredThroughLsn) break;
            if (member.LastLsn <= coveredThroughLsn) continue;
            joined.Add(member);
            coveredThroughLsn = member.LastLsn;
        }
        var members = joined.Select((member, index) => new RestorePointMember(member.ArtifactId, member.BackupType, index + 1,
            member.ProvenThrough, member.FirstLsn, member.LastLsn, member.LastValidRestoreTime, member.HasBulkLoggedData)).ToArray();
        var last = members[^1];
        var latest = last.At;
        var visiblePoints = points.Where(point => point.At <= latest).ToArray();
        var broken = ordered.Where(member => member.ChainId == anchor.ChainId)
            .FirstOrDefault(member => member.AdmissionState == BackupChainAdmissionState.Broken && member.BrokenReason is not null)?.BrokenReason;
        return new(anchor.ChainId, anchor.ArtifactId, anchor.DatabaseName, anchor.DatabaseFamilyId,
            last.IsLog ? RestorePointPathKind.LogBacked : RestorePointPathKind.DataOnly,
            anchor.BackupFinishedAt, latest, last.IsLog && last.LastValidRestoreTime is null, members.Length, broken, members, visiblePoints);
    }

    private static RestorePointTargetResolution ResolveTarget(IReadOnlyList<RestorePointPath> paths, DateTimeOffset target, DateTimeOffset now)
    {
        if (paths.Count == 0) return new(RestorePointTargetOutcome.NoPath, target, null, null, [], null, null, "no-restorable-path");
        foreach (var path in paths)
        {
            if (MembersFor(path, target) is not { } members) continue;
            return new(RestorePointTargetOutcome.Covered, target, target, path.ChainId, members, null, null, null);
        }
        var segments = paths.SelectMany(Segments).ToArray();
        var before = segments.Where(segment => segment.LatestAt <= target).OrderByDescending(segment => segment.LatestAt).ThenByDescending(segment => segment.EarliestAt).FirstOrDefault();
        var after = segments.Where(segment => segment.EarliestAt >= target).OrderBy(segment => segment.EarliestAt).ThenBy(segment => segment.LatestAt).FirstOrDefault();
        var reason = target > now ? "future" : before is null ? "before-coverage" : "after-coverage";
        return new(RestorePointTargetOutcome.Uncovered, target, null, null, [], before, after, reason);
    }

    private static IEnumerable<RestorePointRange> Segments(RestorePointPath path)
    {
        yield return new(path.EarliestAt, path.LatestAt);
        foreach (var point in path.Points) yield return new(point.At, point.At);
    }

    private static IReadOnlyList<RestorePointMember>? MembersFor(RestorePointPath path, DateTimeOffset target)
    {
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
            proven = log.At;
        }
        return proven >= target ? result : null;
    }
}
