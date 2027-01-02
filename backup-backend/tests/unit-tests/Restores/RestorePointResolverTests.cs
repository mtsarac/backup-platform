using BackupPlatform.Application.Restores;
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
        string? brokenReason = null, Guid? id = null, decimal first = 100m, decimal last = 200m)
    {
        var member = Member(BackupTypes.Full, at, first, last, restorable: restorable, family: family, admission: admission, brokenReason: brokenReason, anchor: id);
        return id is null ? member : member with { ArtifactId = id.Value, AnchorArtifactId = id.Value };
    }

    private static RestoreChainMember Differential(DateTimeOffset at, Guid anchor, bool restorable = true, decimal? baseLsn = 100m, Guid? family = null)
        => Member(BackupTypes.Differential, at, 200m, 300m, differentialBase: baseLsn, restorable: restorable, family: family, anchor: anchor);

    private static RestoreChainMember Log(DateTimeOffset at, decimal first, decimal last, bool restorable = true, Guid? family = null, Guid? fork = null,
        DateTimeOffset? lastValid = null, bool bulkLogged = false)
        => Member(BackupTypes.TransactionLog, at, first, last, restorable: restorable, family: family, fork: fork, lastValid: lastValid, bulkLogged: bulkLogged);

    private static RestorePointPath SinglePath(RestorePointResolution resolution) => Assert.Single(resolution.Paths);

    [Fact]
    public void Logs_that_end_in_the_same_second_are_all_restored_for_that_time_and_for_latest()
    {
        var full = Full(T0, id: Anchor);
        var end = T0.AddMinutes(10);
        var first = Log(end, 200m, 300m);
        var second = Log(end.AddSeconds(5), 300m, 400m, lastValid: end);

        var latest = RestorePointResolver.Resolve([full, first, second], null, T0.AddHours(1), latest: true);
        var chosen = RestorePointResolver.Resolve([full, first, second], end, T0.AddHours(1));
        var earlier = RestorePointResolver.Resolve([full, first, second], end.AddSeconds(-1), T0.AddHours(1));

        Guid[] all = [full.ArtifactId, first.ArtifactId, second.ArtifactId];
        Assert.Equal(all, latest.Target!.Members.Select(member => member.ArtifactId));
        Assert.Equal(all, chosen.Target!.Members.Select(member => member.ArtifactId));
        Assert.Equal([full.ArtifactId, first.ArtifactId], earlier.Target!.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void A_time_between_the_last_commit_of_a_bulk_logged_log_and_its_backup_ends_the_plan_at_that_log()
    {
        var full = Full(T0, id: Anchor);
        var bulk = Log(T0.AddMinutes(20), 200m, 300m, lastValid: T0.AddMinutes(10), bulkLogged: true);
        var next = Log(T0.AddMinutes(30), 300m, 400m);

        var target = RestorePointResolver.Resolve([full, bulk, next], T0.AddMinutes(15), T0.AddHours(1)).Target!;
        var later = RestorePointResolver.Resolve([full, bulk, next], T0.AddMinutes(25), T0.AddHours(1)).Target!;

        Assert.Equal([full.ArtifactId, bulk.ArtifactId], target.Members.Select(member => member.ArtifactId));
        Assert.Equal([full.ArtifactId, bulk.ArtifactId, next.ArtifactId], later.Members.Select(member => member.ArtifactId));
    }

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
    public void A_target_in_a_gap_with_later_coverage_says_it_is_between_and_names_both_sides()
    {
        var first = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var later = Full(T0.AddHours(2), first: 500m, last: 600m);

        var resolution = RestorePointResolver.Resolve([first, log, later], T0.AddHours(1), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Equal("between-coverage", resolution.Target.Reason);
        Assert.Equal(T0, resolution.Target.NearestBefore!.EarliestAt);
        Assert.Equal(T0.AddMinutes(15), resolution.Target.NearestBefore.LatestAt);
        Assert.Equal(T0.AddHours(2), resolution.Target.NearestAfter!.EarliestAt);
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
    public void An_unavailable_log_does_not_hide_a_later_log_that_covers_the_same_interval()
    {
        var full = Full(T0);
        var missing = Log(T0.AddMinutes(15), 200m, 300m, restorable: false, lastValid: T0.AddMinutes(15));
        var replacement = Log(T0.AddMinutes(30), 200m, 300m, lastValid: T0.AddMinutes(30));
        var after = Log(T0.AddMinutes(45), 300m, 400m, lastValid: T0.AddMinutes(45));
        var resolution = RestorePointResolver.Resolve([full, missing, replacement, after], T0.AddMinutes(45), Now);

        var path = SinglePath(resolution);
        Assert.Equal(T0.AddMinutes(45), path.LatestAt);
        Assert.Contains(path.Members, member => member.ArtifactId == replacement.ArtifactId);
        Assert.Contains(path.Members, member => member.ArtifactId == after.ArtifactId);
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

    [Fact]
    public void A_bulk_logged_log_excludes_its_interior_and_offers_its_endpoint()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var bulk = Log(T0.AddMinutes(30), 300m, 400m, lastValid: T0.AddMinutes(30), bulkLogged: true);

        var inside = RestorePointResolver.Resolve([full, first, bulk], T0.AddMinutes(20), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, inside.Target!.Outcome);
        Assert.Equal("bulk-logged", inside.Target.Reason);
        Assert.Null(inside.Target.EffectiveAt);
        Assert.Equal(T0.AddMinutes(30), inside.Target.NearestAfter!.EarliestAt);
        Assert.Contains(SinglePath(inside).ExcludedRanges, range =>
            range.Reason == "bulk-logged" && range.FromAt == T0.AddMinutes(15) && range.ToAt == T0.AddMinutes(30));

        var endpoint = RestorePointResolver.Resolve([full, first, bulk], T0.AddMinutes(30), Now);

        Assert.Equal(RestorePointTargetOutcome.Covered, endpoint.Target!.Outcome);
        Assert.Equal(T0.AddMinutes(30), endpoint.Target.EffectiveAt);
    }

    [Fact]
    public void The_bulk_logged_tail_uses_no_later_log_until_the_bulk_backup_finishes()
    {
        var full = Full(T0);
        var bulk = Log(T0.AddSeconds(10), 200m, 300m, lastValid: T0.AddSeconds(5), bulkLogged: true);
        var next = Log(T0.AddSeconds(20), 300m, 400m, lastValid: T0.AddSeconds(20));

        var tail = RestorePointResolver.Resolve([full, bulk, next], T0.AddSeconds(6), Now);
        var after = RestorePointResolver.Resolve([full, bulk, next], T0.AddSeconds(11), Now);

        Assert.Equal(RestorePointTargetOutcome.Covered, tail.Target!.Outcome);
        Assert.Equal([full.ArtifactId, bulk.ArtifactId], tail.Target.Members.Select(member => member.ArtifactId));
        Assert.Equal(RestorePointTargetOutcome.Covered, after.Target!.Outcome);
        Assert.Equal([full.ArtifactId, bulk.ArtifactId, next.ArtifactId], after.Target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void A_target_past_the_engine_last_valid_restore_time_is_refused()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(10));
        var resolution = RestorePointResolver.Resolve([full, log], T0.AddMinutes(12), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Null(resolution.Target.EffectiveAt);
        Assert.Equal(T0.AddMinutes(10), resolution.Target.NearestBefore!.LatestAt);
        Assert.False(SinglePath(resolution).LatestIsConservative);
    }

    [Fact]
    public void A_target_past_a_log_finish_without_a_last_valid_restore_time_is_refused()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m);
        var resolution = RestorePointResolver.Resolve([full, log], T0.AddMinutes(16), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Null(resolution.Target.EffectiveAt);
        Assert.True(SinglePath(resolution).LatestIsConservative);
    }

    [Fact]
    public void Explicit_latest_returns_the_effective_time_it_chose()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var resolution = RestorePointResolver.Resolve([full, log], null, Now, latest: true);

        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
        Assert.Null(resolution.Target.RequestedAt);
        Assert.Equal(T0.AddMinutes(15), resolution.Target.EffectiveAt);
        Assert.Equal([full.ArtifactId, log.ArtifactId], resolution.Target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void A_future_target_is_refused_and_never_clamped_to_the_latest_point()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var resolution = RestorePointResolver.Resolve([full, log], Now.AddMinutes(1), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
        Assert.Equal("future", resolution.Target.Reason);
        Assert.Null(resolution.Target.EffectiveAt);
    }

    [Fact]
    public void A_log_spanning_a_new_full_resolves_with_either_anchor_including_before_the_next_log()
    {
        var firstFull = Full(T0, first: 100m, last: 200m);
        var firstLog = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var secondFull = Full(T0.AddMinutes(30), first: 300m, last: 350m);
        var secondLog = Log(T0.AddMinutes(45), 300m, 400m, lastValid: T0.AddMinutes(45));
        var resolution = RestorePointResolver.Resolve([firstFull, firstLog, secondFull, secondLog], T0.AddMinutes(40), Now);

        Assert.Equal(2, resolution.Paths.Count);
        Assert.All(resolution.Paths, path => Assert.Contains(path.Members, member => member.ArtifactId == secondLog.ArtifactId));
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
    }

    [Fact]
    public void When_the_newest_differential_is_unavailable_the_newest_older_one_resolves()
    {
        var full = Full(T0);
        var older = Differential(T0.AddHours(1), full.ArtifactId);
        var newer = Differential(T0.AddHours(2), full.ArtifactId, restorable: false);
        var resolution = RestorePointResolver.Resolve([full, older, newer], T0.AddHours(1), Now);

        var path = SinglePath(resolution);
        Assert.Contains(path.Members, member => member.ArtifactId == older.ArtifactId);
        Assert.DoesNotContain(path.Members, member => member.ArtifactId == newer.ArtifactId);
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
    }

    [Fact]
    public void A_differential_after_a_log_gap_stays_a_data_only_point()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(15), 200m, 300m, lastValid: T0.AddMinutes(15));
        var gap = Log(T0.AddMinutes(30), 500m, 600m, lastValid: T0.AddMinutes(30));
        var differential = Differential(T0.AddMinutes(45), full.ArtifactId);
        var resolution = RestorePointResolver.Resolve([full, log, gap, differential], T0.AddMinutes(45), Now);

        var path = SinglePath(resolution);
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
        Assert.Equal([full.ArtifactId, differential.ArtifactId], resolution.Target.Members.Select(member => member.ArtifactId));
        Assert.DoesNotContain(path.Members, member => member.ArtifactId == gap.ArtifactId);

        var insideGap = RestorePointResolver.Resolve([full, log, gap, differential], T0.AddMinutes(20), Now);
        Assert.Equal(T0.AddMinutes(15), insideGap.Target!.NearestBefore!.LatestAt);
        Assert.Equal(T0.AddMinutes(45), insideGap.Target.NearestAfter!.EarliestAt);
    }

    [Fact]
    public void A_log_and_a_differential_of_the_same_second_are_ordered_by_last_lsn()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(15), 200m, 300m);
        var second = Log(T0.AddMinutes(30), 300m, 400m);
        var differential = Member(BackupTypes.Differential, T0.AddMinutes(30), 200m, 450m, differentialBase: 100m, anchor: full.ArtifactId)
            with { ArtifactId = Guid.Empty };

        var resolution = RestorePointResolver.Resolve([full, first, second, differential], T0.AddMinutes(20), Now);

        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
        Assert.Equal([full.ArtifactId, first.ArtifactId, second.ArtifactId], resolution.Target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void An_older_full_that_no_point_inside_the_period_needs_does_not_exceed_keep_for()
    {
        var older = Full(Now.AddDays(-25));
        var newer = Full(Now.AddDays(-5), first: 300m, last: 350m);

        var window = RestorePointWindow.From(RestorePointResolver.Paths([older, newer]), (TimeSpan.FromDays(10), Now));

        Assert.False(window!.ExceedsKeepFor);
    }

    [Fact]
    public void An_older_full_behind_a_coverage_gap_that_a_differential_needs_exceeds_keep_for()
    {
        var full = Full(Now.AddDays(-12));
        var differential = Differential(Now.AddDays(-5), full.ArtifactId);

        var window = RestorePointWindow.From(RestorePointResolver.Paths([full, differential]), (TimeSpan.FromDays(10), Now));

        Assert.True(window!.ExceedsKeepFor);
    }

    [Fact]
    public void Logs_that_reach_from_an_older_full_into_the_period_exceed_keep_for()
    {
        var older = Full(Now.AddDays(-25));
        var log = Log(Now.AddDays(-5), 200m, 300m);
        var newer = Full(Now.AddDays(-4), first: 300m, last: 350m);

        var window = RestorePointWindow.From(RestorePointResolver.Paths([older, log, newer]), (TimeSpan.FromDays(10), Now));

        Assert.True(window!.ExceedsKeepFor);
    }

    [Fact]
    public void A_time_before_a_differential_is_reached_by_the_log_that_spans_it()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(10), 200m, 250m);
        var differential = Differential(T0.AddMinutes(30), full.ArtifactId);
        var second = Log(T0.AddMinutes(40), 250m, 400m);

        var resolution = RestorePointResolver.Resolve([full, first, differential, second], T0.AddMinutes(20), Now);

        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
        Assert.Equal([full.ArtifactId, first.ArtifactId, second.ArtifactId], resolution.Target.Members.Select(member => member.ArtifactId));
        Assert.Contains(RestorePointResolver.Segments(Assert.Single(resolution.Paths)), range => range.EarliestAt == T0 && range.LatestAt == second.BackupFinishedAt);
        Assert.Equal(RestorePlanCheckOutcome.Valid, RestorePlanValidator.Check(resolution, [full, first, differential, second]).Outcome);
    }

    [Fact]
    public void A_bulk_logged_log_that_spans_a_differential_does_not_open_the_time_before_it()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(10), 200m, 250m);
        var differential = Differential(T0.AddMinutes(30), full.ArtifactId);
        var second = Log(T0.AddMinutes(40), 250m, 400m, bulkLogged: true);

        var resolution = RestorePointResolver.Resolve([full, first, differential, second], T0.AddMinutes(20), Now);

        Assert.Equal(RestorePointTargetOutcome.Uncovered, resolution.Target!.Outcome);
    }

    [Fact]
    public void A_later_log_with_an_older_last_valid_time_does_not_take_back_a_reached_time()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(10), 200m, 250m);
        var second = Log(T0.AddMinutes(20), 250m, 300m) with { LastValidRestoreTime = T0.AddMinutes(5) };

        var target = RestorePointResolver.Resolve([full, first, second], T0.AddMinutes(8), Now).Target!;

        Assert.Equal(RestorePointTargetOutcome.Covered, target.Outcome);
        Assert.Equal([full.ArtifactId, first.ArtifactId], target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void An_idle_log_with_a_last_valid_time_before_its_full_keeps_the_full_restorable()
    {
        var full = Full(T0);
        var log = Log(T0.AddMinutes(10), 200m, 250m) with { LastValidRestoreTime = T0.AddMinutes(-50) };

        var resolution = RestorePointResolver.Resolve([full, log], T0, Now);

        var path = Assert.Single(resolution.Paths);
        Assert.Equal((T0, T0), (path.EarliestAt, path.LatestAt));
        Assert.Equal(RestorePointTargetOutcome.Covered, resolution.Target!.Outcome);
    }

    [Fact]
    public void A_chain_with_restorable_logs_and_a_download_only_full_is_only_by_download()
    {
        var full = Full(T0) with { IsRestorable = false, IsDownloadable = true };

        Assert.True(RestorePointResolver.Resolve([full, Log(T0.AddMinutes(10), 200m, 250m)], null, Now).RestoreOnlyByDownload);
    }

    [Fact]
    public void An_older_fork_needs_older_backups_even_when_another_fork_covers_the_same_times()
    {
        var older = Full(T0);
        var olderLog = Log(T0.AddDays(10), 200m, 250m);
        var newer = Full(T0.AddDays(8)) with { RecoveryForkId = Guid.NewGuid() };
        var newerLog = Log(T0.AddDays(11), 200m, 250m) with { RecoveryForkId = newer.RecoveryForkId };

        var window = RestorePointWindow.From(RestorePointResolver.Paths([older, olderLog, newer, newerLog]), (TimeSpan.FromDays(4), T0.AddDays(11)));

        Assert.True(window!.ExceedsKeepFor);
    }

    [Fact]
    public void A_log_that_does_not_fit_does_not_end_the_way_of_a_full()
    {
        var full = Full(T0);
        var first = Log(T0.AddMinutes(10), 200m, 250m);
        var apart = Log(T0.AddMinutes(20), 260m, 270m);
        var bridge = Log(T0.AddMinutes(20), 250m, 280m);

        var target = RestorePointResolver.Resolve([full, first, apart, bridge], T0.AddMinutes(15), Now).Target!;

        Assert.Equal([full.ArtifactId, first.ArtifactId, bridge.ArtifactId], target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void A_differential_of_the_same_second_does_not_hide_the_log_that_leads_to_it()
    {
        var full = Full(T0);
        var differential = Differential(T0.AddMinutes(30), full.ArtifactId);
        var log = Log(T0.AddMinutes(30), 200m, 300m);

        var target = RestorePointResolver.Resolve([full, differential, log], T0.AddMinutes(10), Now).Target!;

        Assert.Equal([full.ArtifactId, log.ArtifactId], target.Members.Select(member => member.ArtifactId));
    }

    [Fact]
    public void A_differential_of_a_new_recovery_fork_restores_with_its_full_and_the_logs_of_its_fork()
    {
        var full = Full(T0);
        var fork = Guid.NewGuid();
        var differential = Differential(T0.AddMinutes(30), full.ArtifactId) with { RecoveryForkId = fork };
        var log = Log(T0.AddMinutes(40), 200m, 400m) with { RecoveryForkId = fork };

        var target = RestorePointResolver.Resolve([full, differential, log], T0.AddMinutes(35), Now).Target!;

        Assert.Equal([full.ArtifactId, differential.ArtifactId, log.ArtifactId], target.Members.Select(member => member.ArtifactId));
        Assert.Equal([1, 2, 3], target.Members.Select(member => member.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Latest_gives_the_newest_log_of_a_source_whose_clock_runs_ahead(bool olderPath)
    {
        var full = Full(Now.AddMinutes(-20));
        var log = Log(Now.AddMinutes(5), 200m, 300m);
        RestoreChainMember[] members = olderPath ? [Full(Now.AddHours(-2), first: 10m, last: 20m), full, log] : [full, log];

        var resolution = RestorePointResolver.Resolve(members, null, Now, latest: true);

        Assert.Equal(log.BackupFinishedAt, resolution.Target!.EffectiveAt);
        Assert.Equal([full.ArtifactId, log.ArtifactId], resolution.Target.Members.Select(member => member.ArtifactId));
        Assert.True(RestorePlanValidator.Check(resolution, members).IsValid);
        Assert.False(RestorePointResolver.Resolve(members, log.BackupFinishedAt, Now).Target!.IsCovered);
    }

    [Fact]
    public void An_idle_log_over_the_spring_clock_change_keeps_the_restore_points()
    {
        var full = Full(T0);
        var idle = Log(T0.AddMinutes(15), 200m, 250m, lastValid: T0.AddMinutes(-50));

        var alone = SinglePath(RestorePointResolver.Resolve([full, idle], null, Now));
        Assert.Equal((T0, T0), (alone.EarliestAt, alone.LatestAt));

        var next = Log(T0.AddMinutes(30), 250m, 300m);
        var resolution = RestorePointResolver.Resolve([full, idle, next], T0.AddMinutes(20), Now);
        Assert.Equal((T0, T0.AddMinutes(30)), (SinglePath(resolution).EarliestAt, SinglePath(resolution).LatestAt));
        Assert.Equal([full.ArtifactId, idle.ArtifactId, next.ArtifactId], resolution.Target!.Members.Select(member => member.ArtifactId));
    }
    [Fact]
    public void Nearest_moments_come_from_whole_ranges_when_a_sub_second_range_empties()
    {
        var family = Guid.NewGuid();
        var anchor = Guid.NewGuid();
        var full = Full(T0, id: Anchor);
        var older = Log(T0.AddMinutes(10), 200m, 300m);
        var newerFull = Full(T0.AddMinutes(10).AddMilliseconds(200), id: anchor, family: family);
        var tiny = Log(T0.AddMinutes(10).AddMilliseconds(800), 200m, 400m, family: family);
        var later = Log(T0.AddMinutes(20), 400m, 500m, family: family);
        RestoreChainMember[] beforeMembers = [full, older, newerFull, tiny];
        RestoreChainMember[] afterMembers = [.. beforeMembers, later];

        var before = RestorePointResolver.Resolve(beforeMembers, T0.AddMinutes(15), Now).Target!;
        Assert.NotEqual(RestorePointTargetOutcome.Covered, before.Outcome);
        Assert.Equal(T0.AddMinutes(10), before.NearestBefore!.LatestAt);

        var after = RestorePointResolver.Resolve(afterMembers, T0.AddMilliseconds(100).AddMinutes(10), Now).Target!;
        Assert.NotEqual(RestorePointTargetOutcome.Covered, after.Outcome);
        Assert.Equal(T0.AddMinutes(10).AddSeconds(1), after.NearestAfter!.EarliestAt);
    }
}
