using BackupPlatform.Domain.Backups;

namespace BackupPlatform.Domain.Restores;

public static class RestorePlanReasons
{
    public const string MissingPart = "missing-part";
    public const string UnverifiedPart = "unverified-part";
    public const string OutOfOrderPart = "out-of-order-part";
    public const string TargetVersionMismatch = "target-version-mismatch";
    public const string RecoveryModelDisallowed = "recovery-model-disallowed";
    public const string MemberRemoved = "member-removed";
    public const string MemberUnverified = "member-unverified";
    public const string NewerLog = "newer-log";
    public const string PathRemoved = "path-removed";
    public const string SourceTimeZoneUnknown = "source-time-zone-unknown";
    public const string SourceTimeZoneUnknownMessage =
        "A restore to a point in time is not possible because the time zone of the source server is not known for this backup. Restore the latest point or take a new full backup.";
}

public sealed record RestorePlanPart(int Ordinal, Guid ArtifactId, string BackupType, decimal FirstLsn, decimal LastLsn, DateTimeOffset At)
{
    public bool IsLog => BackupType == BackupTypes.TransactionLog;
}

public sealed record RestorePlan(Guid ChainId, Guid AnchorArtifactId, string DatabaseName, Guid DatabaseFamilyId,
    DateTimeOffset? RequestedAt, DateTimeOffset EffectiveAt, IReadOnlyList<RestorePlanPart> Parts, IReadOnlyList<Guid> PathArtifactIds)
{
    public IReadOnlyList<Guid> PartsNeedingSourceOffset() =>
        RequestedAt is { } requested && Parts[^1] is { IsLog: true } last && requested < last.At
            ? [.. Parts.TakeLast(2).Select(part => part.ArtifactId)]
            : [];

    public string Identity => string.Join(':', "restore-plan-v1", ChainId.ToString("D"), AnchorArtifactId.ToString("D"),
        RequestedAt?.ToUniversalTime().ToString("O") ?? "latest", EffectiveAt.ToUniversalTime().ToString("O"),
        string.Join(',', PathArtifactIds.Select(artifactId => artifactId.ToString("D"))));
}

public enum RestorePlanCheckOutcome
{
    Valid = 1,
    Invalid,
    Changed
}

public sealed record RestorePlanCheck(RestorePlanCheckOutcome Outcome, RestorePlan? Plan, string? Reason,
    RestorePointRange? NearestBefore = null, RestorePointRange? NearestAfter = null)
{
    public bool IsValid => Outcome == RestorePlanCheckOutcome.Valid;
    public bool RequiresConfirmation => Outcome == RestorePlanCheckOutcome.Changed;
}

public static class RestorePlanValidator
{
    public static RestorePlanCheck Check(RestorePointResolution resolution, IReadOnlyList<RestoreChainMember>? members = null,
        string? sourceVersion = null, string? targetVersion = null)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        var target = resolution.Target;
        if (target is null) return new(RestorePlanCheckOutcome.Invalid, null, RestorePointResolver.NoPathReason);
        if (target.Outcome != RestorePointTargetOutcome.Covered || target.EffectiveAt is null)
            return new(RestorePlanCheckOutcome.Invalid, null, TargetReason(target), target.NearestBefore, target.NearestAfter);
        var path = resolution.Paths.FirstOrDefault(candidate => candidate.ChainId == target.ChainId);
        if (path is null) return new(RestorePlanCheckOutcome.Invalid, null, RestorePointResolver.NoPathReason);
        var byId = members?.ToDictionary(member => member.ArtifactId);
        var anchor = target.Members[0];
        var covered = anchor.LastLsn;
        foreach (var member in target.Members)
        {
            if (byId is not null)
            {
                if (!byId.TryGetValue(member.ArtifactId, out var raw)) return new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.MissingPart, target.NearestBefore, target.NearestAfter);
                if (!raw.IsRestorable) return new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.UnverifiedPart, target.NearestBefore, target.NearestAfter);
            }
            if (member.Ordinal == 1) continue;
            if (member.IsLog)
            {
                if (member.FirstLsn > covered) return new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.OutOfOrderPart, target.NearestBefore, target.NearestAfter);
                if (member.LastLsn > covered) covered = member.LastLsn;
            }
            else
            {
                if (byId is not null && byId.TryGetValue(member.ArtifactId, out var differential) && differential.DifferentialBaseLsn != anchor.FirstLsn)
                    return new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.OutOfOrderPart, target.NearestBefore, target.NearestAfter);
                if (member.LastLsn > covered) covered = member.LastLsn;
            }
        }
        var logBacked = target.Members.Any(member => member.IsLog);
        if (logBacked && target.Members.Any(member => member.IsLog && string.Equals(member.RecoveryModel, BackupRecoveryModels.Simple, StringComparison.OrdinalIgnoreCase)))
            return new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.RecoveryModelDisallowed, target.NearestBefore, target.NearestAfter);
        if (MajorVersion(sourceVersion) is { } source && MajorVersion(targetVersion) is { } targetMajor && targetMajor < source)
            return new(RestorePlanCheckOutcome.Invalid, null, RestorePlanReasons.TargetVersionMismatch, target.NearestBefore, target.NearestAfter);
        var parts = target.Members.Select(member => new RestorePlanPart(member.Ordinal, member.ArtifactId, member.BackupType, member.FirstLsn, member.LastLsn, member.At)).ToArray();
        var plan = new RestorePlan(path.ChainId, path.AnchorArtifactId, path.DatabaseName, path.DatabaseFamilyId, target.RequestedAt, target.EffectiveAt.Value,
            parts, [.. path.Members.Select(member => member.ArtifactId)]);
        return new(RestorePlanCheckOutcome.Valid, plan, null);
    }

    public static RestorePlanCheck Revalidate(RestorePlan stored, RestorePointResolution fresh, IReadOnlyList<RestoreChainMember> members,
        string? sourceVersion = null, string? targetVersion = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var check = Check(fresh, members, sourceVersion, targetVersion);
        var byId = members.ToDictionary(member => member.ArtifactId);
        if (stored.PathArtifactIds.Any(id => !byId.ContainsKey(id))) return Changed(check, RestorePlanReasons.MemberRemoved);
        if (stored.PathArtifactIds.Any(id => !byId[id].IsRestorable)) return Changed(check, RestorePlanReasons.MemberUnverified);
        if (check.Outcome == RestorePlanCheckOutcome.Valid && check.Plan!.Identity == stored.Identity) return check with { Plan = stored };
        if (check.Plan is not null && check.Plan.PathArtifactIds.Any(id => !stored.PathArtifactIds.Contains(id))) return Changed(check, RestorePlanReasons.NewerLog);
        if (check.Outcome == RestorePlanCheckOutcome.Invalid) return Changed(check, check.Reason ?? RestorePlanReasons.PathRemoved);
        return Changed(check, RestorePlanReasons.OutOfOrderPart);
    }

    public static int? MajorVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        for (var index = 0; index < value.Length; index++)
        {
            if (!char.IsAsciiDigit(value[index])) continue;
            var end = index;
            while (end < value.Length && char.IsAsciiDigit(value[end])) end++;
            if (end + 1 < value.Length && value[end] == '.' && char.IsAsciiDigit(value[end + 1]) && int.TryParse(value[index..end], out var major)) return major;
            index = end - 1;
        }
        return null;
    }

    private static RestorePlanCheck Changed(RestorePlanCheck check, string reason) => check with { Outcome = RestorePlanCheckOutcome.Changed, Reason = reason };

    private static string TargetReason(RestorePointTargetResolution target) => target.Reason ?? target.Outcome switch
    {
        RestorePointTargetOutcome.NoPath => RestorePointResolver.NoPathReason,
        _ => RestorePointResolver.AfterCoverageReason
    };
}
