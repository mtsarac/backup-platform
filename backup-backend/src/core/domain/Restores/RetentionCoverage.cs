namespace BackupPlatform.Domain.Restores;

public static class RetentionCoverage
{
    public static IReadOnlyList<RestorePointRange> Within(IReadOnlyList<RestoreChainMember> members, DateTimeOffset keepFrom, DateTimeOffset now) =>
        Merge(RestorePointResolver.Paths(members).SelectMany(RestorePointResolver.Segments)
            .Select(range => Clip(range, keepFrom, now)).OfType<RestorePointRange>());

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
