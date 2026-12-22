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
    public void A_member_is_needed_only_when_removing_it_shrinks_the_promised_coverage()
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

        Assert.True(RetentionPathGuard.IsNeededByRestorePath(members, logA1));
        Assert.False(RetentionPathGuard.IsNeededByRestorePath(members, logA2));
        Assert.False(RetentionPathGuard.IsNeededByRestorePath(members, logB1));
        Assert.True(RetentionPathGuard.IsNeededByRestorePath(members, anchorA));
        Assert.False(RetentionPathGuard.IsNeededByRestorePath(members, anchorB));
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

        Assert.False(RetentionPathGuard.IsNeededByRestorePath(members, anchorB));
        Assert.True(RetentionPathGuard.IsNeededByRestorePath(members, anchorB, pinned));
    }
}
