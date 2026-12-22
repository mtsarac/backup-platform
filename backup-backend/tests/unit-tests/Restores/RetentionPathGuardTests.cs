using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests.Restores;

public sealed class RetentionPathGuardTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static RestoreChainMember Member(Guid id, Guid anchor, string type, DateTimeOffset at, decimal first, decimal last, bool restorable = true) => new()
    {
        ArtifactId = id,
        ChainId = Guid.NewGuid(),
        AnchorArtifactId = anchor,
        DatabaseName = "Sales",
        DatabaseFamilyId = Family,
        BackupType = type,
        FirstLsn = first,
        LastLsn = last,
        RecoveryForkId = Fork,
        BackupFinishedAt = at,
        LastValidRestoreTime = at,
        IsRestorable = restorable
    };

    [Fact]
    public void The_plan_never_removes_a_member_the_promised_coverage_needs()
    {
        var anchorA = Guid.NewGuid();
        var anchorB = Guid.NewGuid();
        var logA1 = Guid.NewGuid();
        var logA2 = Guid.NewGuid();
        var logB1 = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchorA, anchorA, BackupTypes.Full, T0, 100, 110),
            Member(logA1, anchorA, BackupTypes.TransactionLog, T0.AddHours(1), 110, 120),
            Member(logA2, anchorA, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130),
            Member(anchorB, anchorB, BackupTypes.Full, T0.AddHours(1), 100, 120),
            Member(logB1, anchorB, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130)
        ];
        var promised = RetentionPathGuard.PromisedCoverage(members);
        var decision = RetentionPathGuard.Decide(members, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        var remaining = members.Where(member => !decision.RemovableArtifactIds.Contains(member.ArtifactId)).ToArray();

        Assert.Equal(promised, RetentionPathGuard.PromisedCoverage(remaining));
        Assert.Contains(anchorA, decision.NeededArtifactIds);
        Assert.Contains(logA1, decision.NeededArtifactIds);
        Assert.NotEmpty(decision.RemovableArtifactIds);
    }

    [Fact]
    public void A_log_after_a_gap_is_outside_every_path_and_is_not_needed()
    {
        var anchor = Guid.NewGuid();
        var covered = Guid.NewGuid();
        var afterGap = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchor, anchor, BackupTypes.Full, T0, 100, 110),
            Member(covered, anchor, BackupTypes.TransactionLog, T0.AddHours(1), 110, 120),
            Member(afterGap, anchor, BackupTypes.TransactionLog, T0.AddHours(3), 130, 140)
        ];

        Assert.True(RetentionPathGuard.IsNeededByRestorePath(members, covered));
        Assert.False(RetentionPathGuard.IsNeededByRestorePath(members, afterGap));
    }

    [Fact]
    public void A_missing_or_damaged_copy_is_not_a_member_of_the_path()
    {
        var anchor = Guid.NewGuid();
        var goodLog = Guid.NewGuid();
        var damagedLog = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchor, anchor, BackupTypes.Full, T0, 100, 110),
            Member(goodLog, anchor, BackupTypes.TransactionLog, T0.AddHours(1), 110, 120),
            Member(damagedLog, anchor, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130, restorable: false)
        ];

        Assert.True(RetentionPathGuard.IsNeededByRestorePath(members, goodLog));
        Assert.False(RetentionPathGuard.IsNeededByRestorePath(members, damagedLog));
    }

    [Fact]
    public void A_pinned_or_running_restore_keeps_its_members_even_when_coverage_would_survive()
    {
        var anchorA = Guid.NewGuid();
        var anchorB = Guid.NewGuid();
        var logB1 = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchorA, anchorA, BackupTypes.Full, T0, 100, 110),
            Member(anchorA, anchorA, BackupTypes.TransactionLog, T0.AddHours(2), 110, 130),
            Member(anchorB, anchorB, BackupTypes.Full, T0, 100, 110),
            Member(logB1, anchorB, BackupTypes.TransactionLog, T0.AddHours(2), 110, 130)
        ];
        var pinned = new HashSet<Guid> { anchorB };

        var decision = RetentionPathGuard.Decide(members, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        Assert.Single(new[] { anchorA, anchorB }, id => decision.NeededArtifactIds.Contains(id));
        Assert.Contains(anchorB, RetentionPathGuard.Decide(members, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, pinned).NeededArtifactIds);
    }

    [Fact]
    public void Two_logs_covering_the_same_interval_are_not_both_removable()
    {
        var anchor = Guid.NewGuid();
        var logA = Guid.NewGuid();
        var logB = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchor, anchor, BackupTypes.Full, T0, 100, 120),
            Member(logA, anchor, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130),
            Member(logB, anchor, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130)
        ];

        Assert.Equal(1, new[] { logA, logB }.Count(id => !RetentionPathGuard.IsNeededByRestorePath(members, id)));
    }

    [Fact]
    public void A_marked_alternative_no_longer_protects_a_second_removal()
    {
        var anchor = Guid.NewGuid();
        var logA = Guid.NewGuid();
        var logB = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchor, anchor, BackupTypes.Full, T0, 100, 120),
            Member(logA, anchor, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130) with { IsCommittedForRemoval = true },
            Member(logB, anchor, BackupTypes.TransactionLog, T0.AddHours(2), 120, 130)
        ];

        var decision = RetentionPathGuard.Decide(members, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);

        Assert.Contains(logB, decision.NeededArtifactIds);
        Assert.DoesNotContain(logA, decision.NeededArtifactIds);
        Assert.DoesNotContain(logA, decision.RemovableArtifactIds);
    }

    [Fact]
    public void A_chain_older_than_the_keep_period_is_not_needed_but_is_needed_while_the_period_reaches_it()
    {
        var anchor = Guid.NewGuid();
        var log = Guid.NewGuid();
        RestoreChainMember[] members =
        [
            Member(anchor, anchor, BackupTypes.Full, T0, 100, 110),
            Member(log, anchor, BackupTypes.TransactionLog, T0.AddHours(1), 110, 120)
        ];

        Assert.Contains(anchor, RetentionPathGuard.Decide(members, T0.AddMinutes(-1), T0.AddHours(2)).NeededArtifactIds);
        Assert.Empty(RetentionPathGuard.Decide(members, T0.AddHours(2), T0.AddDays(3)).NeededArtifactIds);
    }
}
