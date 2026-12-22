namespace BackupPlatform.Domain.Restores;

public sealed record RetentionPathDecision(IReadOnlySet<Guid> NeededArtifactIds, IReadOnlySet<Guid> RemovableArtifactIds);

public static class RetentionPathGuard
{
    public static RetentionPathDecision Decide(IReadOnlyList<RestoreChainMember> members, DateTimeOffset keepFrom, DateTimeOffset now,
        IReadOnlySet<Guid>? pinnedArtifactIds = null)
    {
        ArgumentNullException.ThrowIfNull(members);
        var active = members.Where(member => !member.IsCommittedForRemoval).ToList();
        var promised = PromisedCoverage(active, keepFrom, now);
        var needed = new HashSet<Guid>();
        var removable = new HashSet<Guid>();
        foreach (var candidate in active.OrderBy(member => member.BackupFinishedAt).ThenBy(member => member.ArtifactId))
        {
            if (pinnedArtifactIds?.Contains(candidate.ArtifactId) == true)
            {
                needed.Add(candidate.ArtifactId);
                continue;
            }
            var remaining = active.Where(member => member.ArtifactId != candidate.ArtifactId).ToList();
            if (!PromisedCoverage(remaining, keepFrom, now).SequenceEqual(promised))
            {
                needed.Add(candidate.ArtifactId);
                continue;
            }
            removable.Add(candidate.ArtifactId);
            active = remaining;
        }
        return new(needed, removable);
    }

    public static bool IsNeededByRestorePath(IReadOnlyList<RestoreChainMember> members, Guid artifactId, IReadOnlySet<Guid>? pinnedArtifactIds = null) =>
        Decide(members, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, pinnedArtifactIds).NeededArtifactIds.Contains(artifactId);

    public static IReadOnlyList<RestorePointRange> PromisedCoverage(IReadOnlyList<RestoreChainMember> members) => Merge(Coverage(members));

    public static IReadOnlyList<RestorePointRange> PromisedCoverage(IReadOnlyList<RestoreChainMember> members, DateTimeOffset keepFrom, DateTimeOffset now) =>
        Merge(Coverage(members).Select(range => Clip(range, keepFrom, now)).OfType<RestorePointRange>());

    private static IEnumerable<RestorePointRange> Coverage(IReadOnlyList<RestoreChainMember> members) =>
        RestorePointResolver.Paths(members).SelectMany(RestorePointResolver.Segments);

    private static RestorePointRange? Clip(RestorePointRange range, DateTimeOffset keepFrom, DateTimeOffset now)
    {
        var earliest = range.EarliestAt > keepFrom ? range.EarliestAt : keepFrom;
        var latest = range.LatestAt < now ? range.LatestAt : now;
        return earliest <= latest ? new(earliest, latest) : null;
    }

    public static IReadOnlyList<RestorePointRange> Merge(IEnumerable<RestorePointRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        var ordered = ranges.Where(range => range.EarliestAt <= range.LatestAt)
            .OrderBy(range => range.EarliestAt).ThenBy(range => range.LatestAt);
        var merged = new List<RestorePointRange>();
        foreach (var range in ordered)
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
