namespace BackupPlatform.Domain.Restores;

public static class RetentionPathGuard
{
    public static IReadOnlyList<RestorePointRange> PromisedCoverage(IReadOnlyList<RestoreChainMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        return Merge(RestorePointResolver.Paths(members).SelectMany(RestorePointResolver.Segments));
    }

    public static bool IsNeededByRestorePath(IReadOnlyList<RestoreChainMember> members, Guid artifactId, IReadOnlySet<Guid>? pinnedArtifactIds = null)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (pinnedArtifactIds?.Contains(artifactId) == true) return true;
        var family = members.FirstOrDefault(member => member.ArtifactId == artifactId)?.DatabaseFamilyId;
        if (family is not { } familyId) return false;
        var familyMembers = members.Where(member => member.DatabaseFamilyId == familyId).ToArray();
        var promised = PromisedCoverage(familyMembers);
        if (promised.Count == 0) return false;
        var remaining = familyMembers.Where(member => member.ArtifactId != artifactId).ToArray();
        return !promised.SequenceEqual(PromisedCoverage(remaining));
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
