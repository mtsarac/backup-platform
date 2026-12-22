using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RestorePointResolverTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static RestoreChainMember Member(string type, DateTimeOffset at, decimal first, decimal last, decimal? differentialBase = null,
        bool restorable = true, Guid? family = null, Guid? fork = null, DateTimeOffset? lastValid = null,
        BackupChainAdmissionState admission = BackupChainAdmissionState.Active, string? brokenReason = null, bool bulkLogged = false, Guid? anchor = null)
    {
        var id = Guid.NewGuid();
        return new RestoreChainMember
        {
            ArtifactId = id,
            ChainId = Chain,
            AnchorArtifactId = anchor ?? Anchor,
            DatabaseName = "Sales",
            DatabaseFamilyId = family ?? Family,
            BackupType = type,
            FirstLsn = first,
            LastLsn = last,
            DifferentialBaseLsn = differentialBase,
            RecoveryForkId = fork ?? Fork,
            BackupFinishedAt = at,
            LastValidRestoreTime = lastValid,
            HasBulkLoggedData = bulkLogged,
            IsRestorable = restorable,
            AdmissionState = admission,
            BrokenReason = brokenReason
        };
    }

    private static readonly Guid Chain = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301");
    private static readonly Guid Anchor = Guid.Parse("9b2f7c1e-4a6d-4c3b-8e5f-1d2a3b4c5d6e");

    private static RestoreChainMember Full(DateTimeOffset at, bool restorable = true, Guid? family = null, BackupChainAdmissionState admission = BackupChainAdmissionState.Active,
        string? brokenReason = null, Guid? id = null)
    {
        var member = Member(BackupTypes.Full, at, 100m, 200m, restorable: restorable, family: family, admission: admission, brokenReason: brokenReason, anchor: id);
        return id is null ? member : member with { ArtifactId = id.Value, AnchorArtifactId = id.Value };
    }

    private static RestoreChainMember Differential(DateTimeOffset at, Guid anchor, bool restorable = true, decimal? baseLsn = 100m, Guid? family = null)
        => Member(BackupTypes.Differential, at, 200m, 300m, differentialBase: baseLsn, restorable: restorable, family: family, anchor: anchor);

    private static RestoreChainMember Log(DateTimeOffset at, decimal first, decimal last, bool restorable = true, Guid? family = null, Guid? fork = null,
        DateTimeOffset? lastValid = null)
        => Member(BackupTypes.TransactionLog, at, first, last, restorable: restorable, family: family, fork: fork, lastValid: lastValid);

    private static RestorePointPath SinglePath(RestorePointResolution resolution) => Assert.Single(resolution.Paths);

    [Fact]
    public void A_full_only_chain_lists_one_data_only_path_and_covers_its_own_point()
    {
        var full = Full(T0);
        var resolution = RestorePointResolver.Resolve([full], T0, Now);

        var path = SinglePath(resolution);
        Assert.Equal(RestorePointPathKind.DataOnly, path.Kind);
        Assert.Equal(T0, path.EarliestAt);
        Assert.Equal(T0, path.LatestAt);
        Assert.Equal([full.ArtifactId], path.Members.Select(member => member.ArtifactId));
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
        Assert.Equal(T0, resolution.Target.EffectiveAt);
    }

    [Fact]
    public void A_full_plus_differential_chain_orders_the_full_then_the_differential()
    {
        var full = Full(T0);
        var differential = Differential(T0.AddHours(1), full.ArtifactId);
        var resolution = RestorePointResolver.Resolve([full, differential], T0.AddHours(1), Now);

        var path = SinglePath(resolution);
        Assert.Equal(RestorePointPathKind.DataOnly, path.Kind);
        Assert.Equal([BackupTypes.Full, BackupTypes.Differential], path.Members.Select(member => member.BackupType));
        Assert.Equal(T0.AddHours(1), path.LatestAt);
        Assert.Equal(T0.AddHours(1), resolution.Target!.EffectiveAt);
    }

    [Fact]
    public void A_full_plus_differential_plus_logs_chain_orders_every_member_and_ranges_through_the_last_log()
    {
        var full = Full(T0);
        var differential = Differential(T0.AddHours(1), full.ArtifactId);
        var first = Log(T0.AddHours(1).AddMinutes(15), 300m, 400m, lastValid: T0.AddHours(1).AddMinutes(15));
        var second = Log(T0.AddHours(1).AddMinutes(30), 400m, 500m, lastValid: T0.AddHours(1).AddMinutes(30));
        var resolution = RestorePointResolver.Resolve([full, differential, first, second], T0.AddHours(1).AddMinutes(20), Now);

        var path = SinglePath(resolution);
        Assert.Equal(RestorePointPathKind.LogBacked, path.Kind);
        Assert.Equal([full.ArtifactId, differential.ArtifactId, first.ArtifactId, second.ArtifactId], path.Members.Select(member => member.ArtifactId));
        Assert.Equal(T0.AddHours(1).AddMinutes(30), path.LatestAt);
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
        Assert.Equal([full.ArtifactId, differential.ArtifactId, first.ArtifactId, second.ArtifactId], resolution.Target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void A_chain_marked_broken_still_lists_its_earlier_valid_points()
    {
        var full = Full(T0, admission: BackupChainAdmissionState.Broken, brokenReason: "external-full");
        var differential = Differential(T0.AddHours(1), full.ArtifactId);
        var resolution = RestorePointResolver.Resolve([full, differential], T0.AddHours(1), Now);

        var path = SinglePath(resolution);
        Assert.Equal("external-full", path.BrokenReason);
        Assert.Contains(path.Points, point => point.BackupType == BackupTypes.Differential);
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
    }

    [Fact]
    public void A_log_gap_ends_log_coverage_and_keeps_the_data_only_point_before_it()
    {
        var full = Full(T0);
        var differential = Differential(T0.AddHours(1), full.ArtifactId);
        var beforeGap = Log(T0.AddHours(1).AddMinutes(15), 300m, 400m, lastValid: T0.AddHours(1).AddMinutes(15));
        var afterGap = Log(T0.AddHours(1).AddMinutes(45), 500m, 600m, lastValid: T0.AddHours(1).AddMinutes(45));
        var resolution = RestorePointResolver.Resolve([full, differential, beforeGap, afterGap], T0.AddHours(2), Now);

        var path = SinglePath(resolution);
        Assert.Equal(T0.AddHours(1).AddMinutes(15), path.LatestAt);
        Assert.DoesNotContain(path.Members, member => member.ArtifactId == afterGap.ArtifactId);
        Assert.Contains(path.Points, point => point.BackupType == BackupTypes.Differential);
        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Equal(T0.AddHours(1).AddMinutes(15), resolution.Target.NearestBefore!.LatestAt);
    }

    [Fact]
    public void A_target_after_proven_coverage_is_uncovered_rather_than_clamped()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var resolution = RestorePointResolver.Resolve([full, log], T0.AddHours(2), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Null(resolution.Target.EffectiveAt);
        Assert.Equal(T0.AddMinutes(15), resolution.Target.NearestBefore!.LatestAt);
    }

    [Fact]
    public void A_target_in_the_future_is_uncovered_with_no_nearest_after()
    {
        var full = Full(T0);
        var resolution = RestorePointResolver.Resolve([full], Now.AddHours(1), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Null(resolution.Target.NearestAfter);
        Assert.Equal(T0, resolution.Target.NearestBefore!.LatestAt);
    }

    [Fact]
    public void A_target_before_every_point_has_the_path_as_its_nearest_after()
    {
        var full = Full(T0);
        var resolution = RestorePointResolver.Resolve([full], T0.AddHours(-1), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Null(resolution.Target.NearestBefore);
        Assert.Equal(T0, resolution.Target.NearestAfter!.EarliestAt);
    }

    [Fact]
    public void When_the_newest_full_is_unavailable_the_resolver_falls_back_to_the_older_viable_anchor()
    {
        var older = Full(T0);
        var newer = Full(T0.AddHours(2), restorable: false);
        var olderLog = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var resolution = RestorePointResolver.Resolve([older, olderLog, newer], T0.AddMinutes(15), Now);

        var path = SinglePath(resolution);
        Assert.Equal(older.ArtifactId, path.AnchorArtifactId);
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
    }

    [Fact]
    public void An_unavailable_log_ends_coverage_before_it()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var missing = Log(T0.AddMinutes(30), 300m, 400m, restorable: false, lastValid: T0.AddMinutes(30));
        var after = Log(T0.AddMinutes(45), 400m, 500m, lastValid: T0.AddMinutes(45));
        var resolution = RestorePointResolver.Resolve([full, first, missing, after], T0.AddMinutes(45), Now);

        var path = SinglePath(resolution);
        Assert.Equal(T0.AddMinutes(15), path.LatestAt);
        Assert.DoesNotContain(path.Members, member => member.ArtifactId == after.ArtifactId);
    }

    [Fact]
    public void A_log_without_a_last_valid_restore_time_makes_the_range_conservative()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m);
        var resolution = RestorePointResolver.Resolve([full, log], T0.AddMinutes(15), Now);

        Assert.True(SinglePath(resolution).LatestIsConservative);
    }

    [Fact]
    public void Two_database_families_resolve_to_two_paths_each_with_its_own_range()
    {
        var otherFamily = Guid.Parse("1d5f2a55-3a08-4b17-9b0e-7c1a5e3f0c21");
        var first = Full(T0);
        var second = Full(T0.AddHours(1), family: otherFamily);
        var resolution = RestorePointResolver.Resolve([first, second], T0.AddHours(1), Now);

        Assert.Equal(2, resolution.Paths.Count);
        Assert.Equal([T0, T0.AddHours(1)], resolution.Paths.OrderBy(path => path.EarliestAt).Select(path => path.EarliestAt));
        Assert.All(resolution.Paths, path => Assert.Equal("Sales", path.DatabaseName));
    }
}
