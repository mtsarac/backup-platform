using BackupPlatform.Domain.Backups;

namespace BackupPlatform.UnitTests.Backup;

public sealed class BackupChainJoinTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid OtherFamily = Guid.Parse("1d5f2a55-3a08-4b17-9b0e-7c1a5e3f0c21");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly Guid OtherFork = Guid.Parse("2b3c4d5e-6f70-4819-a2b3-c4d5e6f70819");
    private static readonly DateTimeOffset Finish = new(2026, 12, 20, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_log_that_starts_at_the_required_lsn_and_moves_forward_extends_the_path()
    {
        var position = new BackupChainPosition(Family, Fork, 100m);

        var outcome = position.Join(Log(100m, 150m));

        Assert.Equal(BackupChainJoinOutcome.Extended, outcome);
    }

    [Fact]
    public void An_overlapping_log_that_still_moves_coverage_forward_is_replay_not_a_gap()
    {
        var position = new BackupChainPosition(Family, Fork, 100m);

        var outcome = position.Join(Log(80m, 150m));

        Assert.Equal(BackupChainJoinOutcome.Replay, outcome);
        Assert.NotEqual(BackupChainJoinOutcome.Gap, outcome);
    }

    [Fact]
    public void A_log_whose_first_lsn_passes_the_required_lsn_is_a_gap()
    {
        var position = new BackupChainPosition(Family, Fork, 100m);

        Assert.Equal(BackupChainJoinOutcome.Gap, position.Join(Log(101m, 150m)));
    }

    [Fact]
    public void A_log_from_another_recovery_fork_is_a_fork_mismatch_distinct_from_a_gap()
    {
        var position = new BackupChainPosition(Family, Fork, 100m);

        var outcome = position.Join(Log(100m, 150m, fork: OtherFork));

        Assert.Equal(BackupChainJoinOutcome.ForkMismatch, outcome);
        Assert.NotEqual(BackupChainJoinOutcome.Gap, outcome);
    }

    [Theory]
    [InlineData(90, 100)]
    [InlineData(90, 90)]
    public void A_log_whose_last_lsn_does_not_move_forward_is_refused(int first, int last)
    {
        var position = new BackupChainPosition(Family, Fork, 100m);

        Assert.Equal(BackupChainJoinOutcome.NoForwardProgress, position.Join(Log(first, last)));
    }

    [Fact]
    public void A_log_spanning_a_new_full_is_usable_with_either_compatible_anchor()
    {
        var oldAnchor = new BackupChainPosition(Family, Fork, 100m);
        var newAnchor = new BackupChainPosition(Family, Fork, 150m);
        var spanning = Log(90m, 200m);

        Assert.Equal(BackupChainJoinOutcome.Replay, oldAnchor.Join(spanning));
        Assert.Equal(BackupChainJoinOutcome.Replay, newAnchor.Join(spanning));
    }

    [Fact]
    public void A_log_taken_between_a_full_and_the_next_log_is_replay_for_the_following_log()
    {
        var anchor = new BackupChainPosition(Family, Fork, 100m);
        var first = Log(90m, 110m);
        Assert.Equal(BackupChainJoinOutcome.Replay, anchor.Join(first));

        var next = Log(90m, 130m);

        Assert.Equal(BackupChainJoinOutcome.Replay, new BackupChainPosition(Family, Fork, first.LastLsn).Join(next));
    }

    [Fact]
    public void A_log_spanning_a_differential_is_usable_with_the_differential_anchor()
    {
        var differential = new BackupChainPosition(Family, Fork, 180m);

        Assert.Equal(BackupChainJoinOutcome.Replay, differential.Join(Log(120m, 200m)));
    }

    [Fact]
    public void A_recreated_database_with_the_same_name_does_not_join_the_old_chain()
    {
        var oldChain = new BackupChainPosition(Family, Fork, 100m);
        var recreated = Log(100m, 150m, family: OtherFamily);

        Assert.Equal("Sales", recreated.DatabaseName);
        Assert.Equal(BackupChainJoinOutcome.FamilyMismatch, oldChain.Join(recreated));
    }

    [Fact]
    public void Exact_lsn_comparison_holds_for_the_ten_byte_numeric_form()
    {
        const decimal tenByteMaximum = 1208925819614629174706175m;
        var position = new BackupChainPosition(Family, Fork, tenByteMaximum - 1);

        Assert.Equal(BackupChainJoinOutcome.Extended, position.Join(Log(tenByteMaximum - 1, tenByteMaximum)));
        Assert.Equal(BackupChainJoinOutcome.NoForwardProgress, position.Join(Log(tenByteMaximum - 1, tenByteMaximum - 1)));
        Assert.Equal((decimal)(double)(tenByteMaximum - 1), (decimal)(double)tenByteMaximum);
    }

    private static BackupChainMetadata Log(decimal first, decimal last, Guid? family = null, Guid? fork = null) =>
        new(BackupTypes.TransactionLog, first, last, null, null, family ?? Family, fork ?? Fork, null,
            Finish, null, "Full", false, false, "Sales");
}
