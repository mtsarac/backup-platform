using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.UnitTests.Backup;

public sealed class BackupChainAdmissionTests
{
    private static readonly Guid Family = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid OtherFamily = Guid.Parse("1d5f2a55-3a08-4b17-9b0e-7c1a5e3f0c21");
    private static readonly Guid Fork = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly Guid OtherFork = Guid.Parse("2b3c4d5e-6f70-4819-a2b3-c4d5e6f70819");
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Finish = T0.AddMinutes(30);

    [Fact]
    public void Each_observed_condition_breaks_the_chain_with_its_own_reason()
    {
        var reasons = new[]
        {
            BreakOf(chain => chain.AdmitLog(Log(101m, 150m), new BackupChainPosition(Family, Fork, 100m))),
            BreakOf(chain => chain.AdmitLog(Log(90m, 150m, fork: OtherFork), new BackupChainPosition(Family, Fork, 100m))),
            BreakOf(chain => chain.AdmitLog(Log(90m, 150m, fork: OtherFork, forkPoint: 120m), new BackupChainPosition(Family, Fork, 100m))),
            BreakOf(chain => chain.AdmitDifferential(Differential(200m), anchor: null)),
            BreakOf(chain => chain.ObserveRequiredMemberUnavailable(T0)),
            BreakOf(chain => chain.ObserveExternalFull(T0)),
            BreakOf(chain => chain.ObserveExternalLog(T0))
        };

        Assert.Equal(reasons.Length, reasons.Distinct().Count());
        Assert.Equal(reasons.Length, reasons.Select(BackupChainBreakReasonText.Of).Distinct().Count());
        Assert.All(reasons.Select(BackupChainBreakReasonText.Of), text => Assert.False(string.IsNullOrWhiteSpace(text)));
        Assert.Contains(BackupChainBreakReason.ResetFork, reasons);
    }

    [Fact]
    public void A_simple_switch_records_an_event_without_breaking_and_the_next_reset_fork_breaks()
    {
        var chain = Chain();

        var simple = chain.ObserveRecoveryModel(BackupRecoveryModels.Simple);

        Assert.Equal(BackupChainAdmissionOutcome.Recorded, simple.Outcome);
        Assert.Equal(BackupChainAdmissionEvent.SimpleRecoveryModel, simple.Event);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Null(chain.BrokenReason);

        var reset = chain.AdmitLog(Log(90m, 150m, fork: OtherFork, forkPoint: 120m), new BackupChainPosition(Family, Fork, 100m));

        Assert.Equal(BackupChainAdmissionOutcome.Broken, reset.Outcome);
        Assert.Equal(BackupChainBreakReason.ResetFork, reset.BreakReason);
        Assert.Equal("reset-fork", chain.BrokenReason);
        Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
    }

    [Theory]
    [InlineData(BackupRecoveryModels.Full)]
    [InlineData(BackupRecoveryModels.BulkLogged)]
    public void A_logged_recovery_model_records_its_own_event_without_breaking(string recoveryModel)
    {
        var chain = Chain();

        var result = chain.ObserveRecoveryModel(recoveryModel);

        Assert.Equal(BackupChainAdmissionOutcome.Recorded, result.Outcome);
        Assert.Equal(BackupChainAdmissionEvent.FullRecoveryModel, result.Event);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Null(chain.BrokenReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Unknown")]
    [InlineData("Standby")]
    public void An_unknown_recovery_model_records_no_break(string recoveryModel)
    {
        var chain = Chain();

        var result = chain.ObserveRecoveryModel(recoveryModel);

        Assert.Equal(BackupChainAdmissionOutcome.Skipped, result.Outcome);
        Assert.Null(result.BreakReason);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
        Assert.Null(chain.BrokenReason);
    }

    [Fact]
    public void A_closed_or_broken_chain_accepts_no_new_member()
    {
        var closed = Chain();
        closed.Close(T0.AddMinutes(1));
        var broken = Chain();
        broken.Break(BackupChainBreakReason.LogCoverage, T0.AddMinutes(1));

        foreach (var chain in new[] { closed, broken })
        {
            Assert.Equal(BackupChainAdmissionOutcome.Skipped, chain.AdmitLog(Log(100m, 150m), new BackupChainPosition(Family, Fork, 100m)).Outcome);
            Assert.Equal(BackupChainAdmissionOutcome.Skipped, chain.AdmitDifferential(Differential(200m), Full(100m)).Outcome);
            Assert.Throws<InvalidOperationException>(() => chain.RecordMember(T0.AddMinutes(2)));
        }
    }

    [Fact]
    public void After_a_break_differential_and_log_occurrences_are_skipped_until_a_new_full_anchors()
    {
        var broken = Chain();
        broken.Break(BackupChainBreakReason.ExternalLog, T0.AddMinutes(1));

        Assert.Equal(BackupChainAdmissionOutcome.Skipped, broken.AdmitLog(Log(100m, 150m), new BackupChainPosition(Family, Fork, 100m)).Outcome);
        Assert.Equal(BackupChainAdmissionOutcome.Skipped, broken.AdmitDifferential(Differential(200m), Full(100m)).Outcome);

        var anchoredByNewFull = Chain();
        var log = anchoredByNewFull.AdmitLog(Log(100m, 150m), new BackupChainPosition(Family, Fork, 100m));

        Assert.Equal(BackupChainAdmissionOutcome.Accepted, log.Outcome);
        Assert.Equal(Finish, anchoredByNewFull.LastMemberAt);
    }

    [Fact]
    public void A_recreated_database_family_is_not_joined_and_does_not_break_the_old_chain()
    {
        var chain = Chain();

        var result = chain.AdmitLog(Log(100m, 150m, family: OtherFamily), new BackupChainPosition(Family, Fork, 100m));

        Assert.Equal(BackupChainAdmissionOutcome.Skipped, result.Outcome);
        Assert.Equal(BackupChainAdmissionState.Active, chain.AdmissionState);
    }

    [Fact]
    public void A_matching_differential_base_is_admitted_and_an_overlapping_log_is_replay()
    {
        var chain = Chain();

        Assert.Equal(BackupChainAdmissionOutcome.Accepted, chain.AdmitDifferential(Differential(100m), Full(100m)).Outcome);
        Assert.Equal(BackupChainAdmissionOutcome.Accepted, chain.AdmitLog(Log(100m, 150m), new BackupChainPosition(Family, Fork, 100m)).Outcome);
        Assert.Equal(BackupChainAdmissionOutcome.Replay, chain.AdmitLog(Log(120m, 180m), new BackupChainPosition(Family, Fork, 150m)).Outcome);
    }

    [Fact]
    public void A_copy_only_full_is_never_a_differential_base() =>
        Assert.Equal(BackupChainBreakReason.DifferentialBase, BreakOf(chain => chain.AdmitDifferential(Differential(100m), Full(100m, copyOnly: true))));

    [Fact]
    public void A_differential_must_match_both_the_anchor_base_lsn_and_the_database_family()
    {
        Assert.Equal(BackupChainBreakReason.DifferentialBase, BreakOf(chain => chain.AdmitDifferential(Differential(200m), Full(100m))));
        Assert.Equal(BackupChainBreakReason.DifferentialBase,
            BreakOf(chain => chain.AdmitDifferential(Differential(100m, family: OtherFamily), Full(100m))));
    }

    private static BackupChainBreakReason BreakOf(Func<BackupChain, BackupChainAdmissionResult> observe)
    {
        var chain = Chain();
        var result = observe(chain);
        Assert.Equal(BackupChainAdmissionOutcome.Broken, result.Outcome);
        Assert.Equal(BackupChainAdmissionState.Broken, chain.AdmissionState);
        Assert.Equal(BackupChainBreakReasonText.Of(result.BreakReason!.Value), chain.BrokenReason);
        return result.BreakReason.Value;
    }

    private static BackupChain Chain() =>
        new(Guid.NewGuid(), new TenantId(Guid.NewGuid()), Guid.NewGuid(), new AgentId(Guid.NewGuid()), "Sales", Family, Guid.NewGuid(), T0);

    private static BackupChainMetadata Full(decimal anchorBase, bool copyOnly = false) =>
        new(BackupTypes.Full, anchorBase, anchorBase + 10m, anchorBase, null, Family, Fork, null,
            Finish, null, BackupRecoveryModels.Full, false, copyOnly, "Sales");

    private static BackupChainMetadata Differential(decimal baseLsn, Guid? family = null) =>
        new(BackupTypes.Differential, baseLsn, baseLsn + 50m, null, baseLsn, family ?? Family, Fork, null,
            Finish, null, BackupRecoveryModels.Full, false, false, "Sales");

    private static BackupChainMetadata Log(decimal first, decimal last, Guid? family = null, Guid? fork = null, decimal? forkPoint = null) =>
        new(BackupTypes.TransactionLog, first, last, null, null, family ?? Family, fork ?? Fork, forkPoint,
            Finish, null, BackupRecoveryModels.Full, false, false, "Sales");
}
