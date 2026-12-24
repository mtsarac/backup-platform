using BackupPlatform.Domain.Backups;

namespace BackupPlatform.UnitTests.Scheduling;

public sealed class BackupScheduleEvaluatorTests
{
    private static DateTimeOffset At(int hour, int minute = 0, int day = 5) => new(2026, 10, day, hour, minute, 0, TimeSpan.Zero);

    private static BackupSchedule Hourly(TimeSpan grace, DateTimeOffset? from = null, string cron = "0 * * * *", string zone = "UTC") =>
        BackupSchedule.Create(true, cron, zone, grace, from ?? new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));

    private static BackupSchedulePlan Plan(BackupSchedule schedule, DateTimeOffset now, DateTimeOffset? last = null, bool jobEnabled = true,
        BackupOverlapPolicy overlap = BackupOverlapPolicy.Skip, bool agent = true, Guid? active = null) =>
        BackupScheduleEvaluator.Plan(new BackupScheduleFacts(schedule, jobEnabled, overlap, last, agent, active, now));

    private static OccurrenceResolution Only(BackupSchedulePlan plan, BackupOccurrenceOutcome outcome) => Assert.Single(plan.Resolutions, r => r.Outcome == outcome);


    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    public void BackendReturnsInsideGraceTheMissedOccurrenceRuns(int minute)
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, minute), last: At(9));
        Assert.Equal(At(10), plan.CreateRunFor);
        Assert.Empty(plan.Resolutions);
        Assert.Null(plan.Deferred);
    }

    [Fact]
    public void BackendReturnsOutsideGraceNothingRunsAndTheMissIsRecorded()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 45), last: At(9));
        Assert.Null(plan.CreateRunFor);
        var missed = Assert.Single(plan.Resolutions);
        Assert.Equal(At(10), missed.ScheduledAt);
        Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, missed.Outcome);
        Assert.Equal(BackupOccurrenceReasons.GraceElapsed, missed.Reason);
    }

    [Fact]
    public void LatenessExactlyEqualToGraceStillRunsAndOneSecondMoreDoesNot()
    {
        var schedule = Hourly(TimeSpan.FromMinutes(30));
        Assert.Equal(At(10), Plan(schedule, At(10, 30), last: At(9)).CreateRunFor);
        Assert.Null(Plan(schedule, At(10, 30).AddSeconds(1), last: At(9)).CreateRunFor);
    }


    [Fact]
    public void SeveralMissedOccurrencesOnlyTheLatestEligibleOneRuns()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(90)), At(10, 20), last: At(7));
        Assert.Equal(At(10), plan.CreateRunFor);
        var eight = Assert.Single(plan.Resolutions, r => r.ScheduledAt == At(8));
        Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, eight.Outcome);
        var nine = Assert.Single(plan.Resolutions, r => r.ScheduledAt == At(9));
        Assert.Equal(BackupOccurrenceOutcome.MissedSuperseded, nine.Outcome);
        Assert.Equal(BackupOccurrenceReasons.SupersededByLater, nine.Reason);
        Assert.Equal(2, plan.Resolutions.Count);
    }

    [Fact]
    public void HourlyScheduleThreeHoursDownWithNinetyMinutesGraceRunsOneBackupNotThree()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(90)), At(12, 5), last: At(9));
        Assert.Equal(At(12), plan.CreateRunFor);
        Assert.Equal([At(10), At(11)], plan.Resolutions.Select(r => r.ScheduledAt));
        Assert.DoesNotContain(plan.Resolutions, r => r.Outcome == BackupOccurrenceOutcome.RunCreated);
    }

    [Fact]
    public void SeveralMissedAllPastGraceNoneRunsAndAllAreRecordedExpired()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(13, 45), last: At(8));
        Assert.Null(plan.CreateRunFor);
        Assert.Equal([At(9), At(10), At(11), At(12), At(13)], plan.Resolutions.Select(r => r.ScheduledAt));
        Assert.All(plan.Resolutions.Take(4), r => Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, r.Outcome));
        Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, plan.Resolutions[^1].Outcome);
    }

    [Fact]
    public void AMinuteScheduleAfterALongOutageNeverStormsAndRecordsAtMostTheCap()
    {
        var schedule = Hourly(TimeSpan.FromMinutes(10), cron: "* * * * *");
        var now = At(12);
        var plan = Plan(schedule, now, last: now.AddDays(-5));
        Assert.Equal(now, plan.CreateRunFor);
        Assert.True(plan.Resolutions.Count <= BackupScheduleEvaluator.MaximumResolutionsPerEvaluation);
        Assert.DoesNotContain(plan.Resolutions, r => r.ScheduledAt == now);
        Assert.Equal(plan.Resolutions.OrderBy(r => r.ScheduledAt).Select(r => r.ScheduledAt), plan.Resolutions.Select(r => r.ScheduledAt));
    }

    [Fact]
    public void QueuePolicyAfterALongOutageStillCreatesOnlyTheLatestRun()
    {
        var schedule = Hourly(TimeSpan.FromHours(2), cron: "*/5 * * * *");
        var plan = Plan(schedule, At(12, 3), last: At(0), overlap: BackupOverlapPolicy.Queue, active: Guid.NewGuid());
        Assert.Equal(At(12), plan.CreateRunFor);
        Assert.DoesNotContain(plan.Resolutions, r => r.Outcome is BackupOccurrenceOutcome.RunCreated or BackupOccurrenceOutcome.SkippedOverlap);
    }

    [Theory]
    [InlineData(10, 59, 30, 10)]
    [InlineData(10, 20, 90, 10)]
    public void OccurrencesAlreadyDecidedAreNeverDecidedAgain(int hour, int minute, int graceMinutes, int lastHour)
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(graceMinutes)), At(hour, minute), last: At(lastHour));
        Assert.Same(BackupSchedulePlan.Nothing, plan);
    }

    [Fact]
    public void OccurrencesOlderThanTheLookbackAreNotEvenLookedAt()
    {
        var schedule = Hourly(TimeSpan.FromDays(7), cron: "0 0 * * *");
        var now = new DateTimeOffset(2026, 10, 30, 0, 30, 0, TimeSpan.Zero);
        var plan = Plan(schedule, now, last: null);
        Assert.All(plan.Resolutions, r => Assert.True(r.ScheduledAt > now - BackupScheduleEvaluator.Lookback));
    }


    [Fact]
    public void ANewScheduleDoesNotCatchUpOccurrencesBeforeItsAnchor()
    {
        var schedule = Hourly(TimeSpan.FromHours(3), from: At(9, 40));
        Assert.Same(BackupSchedulePlan.Nothing, Plan(schedule, At(9, 50), last: null));
        var plan = Plan(schedule, At(10, 5), last: null);
        Assert.Equal(At(10), plan.CreateRunFor);
        Assert.Empty(plan.Resolutions);
    }


    [Fact]
    public void SkipPolicyWithAnActiveRunRecordsSkippedOverlapNamingTheBlockingRunAndCreatesNothing()
    {
        var blocking = Guid.NewGuid();
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 1), last: At(9), overlap: BackupOverlapPolicy.Skip, active: blocking);
        Assert.Null(plan.CreateRunFor);
        var skipped = Only(plan, BackupOccurrenceOutcome.SkippedOverlap);
        Assert.Equal(At(10), skipped.ScheduledAt);
        Assert.Equal(blocking, skipped.RunId);
        Assert.Equal(BackupOccurrenceReasons.ActiveRun, skipped.Reason);
    }

    [Fact]
    public void QueuePolicyWithAnActiveRunStillCreatesTheRunBehindIt()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 1), last: At(9), overlap: BackupOverlapPolicy.Queue, active: Guid.NewGuid());
        Assert.Equal(At(10), plan.CreateRunFor);
        Assert.Empty(plan.Resolutions);
    }

    [Fact]
    public void AnExpiredOccurrenceIsReportedExpiredEvenWhenOverlapWouldAlsoSkipIt()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 45), last: At(9), overlap: BackupOverlapPolicy.Skip, active: Guid.NewGuid());
        Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, Assert.Single(plan.Resolutions).Outcome);
    }


    [Fact]
    public void ADisabledJobFiringAStaleWakeUpRunsNothingAndSaysWhy()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 1), last: At(9), jobEnabled: false);
        Assert.Null(plan.CreateRunFor);
        var decided = Assert.Single(plan.Resolutions);
        Assert.Equal(BackupOccurrenceOutcome.JobDisabled, decided.Outcome);
        Assert.Equal(BackupOccurrenceReasons.JobDisabled, decided.Reason);
        Assert.Equal(At(10), decided.ScheduledAt);
    }

    [Fact]
    public void ADisabledScheduleOnAnEnabledJobIsReportedAsAScheduleNotJobMatter()
    {
        var disabledSchedule = BackupSchedule.Create(false, "0 * * * *", "UTC", TimeSpan.FromMinutes(30), new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        var plan = Plan(disabledSchedule, At(10, 1), last: At(9));
        Assert.Null(plan.CreateRunFor);
        Assert.Equal(BackupOccurrenceReasons.ScheduleDisabled, Assert.Single(plan.Resolutions).Reason);
    }


    [Fact]
    public void OfflineAgentInsideGraceDefersTheOccurrenceWithoutRecordingOrCreatingAnything()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 5), last: At(9), agent: false);
        Assert.Null(plan.CreateRunFor);
        Assert.Equal(At(10), plan.Deferred);
        Assert.Empty(plan.Resolutions);
    }

    [Fact]
    public void TheAgentReturningInsideGraceRunsTheDeferredOccurrenceExactlyOnce()
    {
        var schedule = Hourly(TimeSpan.FromMinutes(30));
        var offline = Plan(schedule, At(10, 5), last: At(9), agent: false);
        Assert.Equal(At(10), offline.Deferred);
        var back = Plan(schedule, At(10, 25), last: At(9), agent: true);
        Assert.Equal(At(10), back.CreateRunFor);
        Assert.Null(back.Deferred);
        Assert.Same(BackupSchedulePlan.Nothing, Plan(schedule, At(10, 26), last: At(10), agent: true));
    }

    [Fact]
    public void TheAgentReturningAfterGraceStartsNothingAndTheMissIsBlamedOnTheAgent()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 40), last: At(9), agent: false);
        Assert.Null(plan.CreateRunFor);
        Assert.Null(plan.Deferred);
        var missed = Assert.Single(plan.Resolutions);
        Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, missed.Outcome);
        Assert.Equal(BackupOccurrenceReasons.AgentUnavailable, missed.Reason);
    }

    [Fact]
    public void AnAgentOfflineAcrossManyOccurrencesRunsOnlyTheLatestWhenItReturnsInsideGrace()
    {
        var schedule = Hourly(TimeSpan.FromMinutes(90));
        var plan = Plan(schedule, At(10, 20), last: At(7), agent: true);
        Assert.Equal(At(10), plan.CreateRunFor);
        Assert.DoesNotContain(plan.Resolutions, r => r.ScheduledAt == At(10));
    }

    [Fact]
    public void ASkipOverlapDecisionDoesNotWaitForAnOfflineAgent()
    {
        var plan = Plan(Hourly(TimeSpan.FromMinutes(30)), At(10, 5), last: At(9), agent: false, active: Guid.NewGuid());
        Assert.Null(plan.Deferred);
        Assert.Equal(BackupOccurrenceOutcome.SkippedOverlap, Assert.Single(plan.Resolutions).Outcome);
    }


    [Theory]
    [InlineData(10, 0)]
    [InlineData(10, 20)]
    [InlineData(10, 59)]
    [InlineData(11, 0)]
    public void HasDueOccurrenceAgreesWithWhetherThePlanDoesAnything(int hour, int minute)
    {
        var schedule = Hourly(TimeSpan.FromMinutes(30));
        var now = At(hour, minute);
        foreach (var last in new DateTimeOffset?[] { null, At(9), At(10) })
        {
            var plan = Plan(schedule, now, last: last, agent: false);
            var acts = plan.Resolutions.Count != 0 || plan.CreateRunFor is not null || plan.Deferred is not null;
            Assert.Equal(acts, BackupScheduleEvaluator.HasDueOccurrence(schedule, last, now));
        }
    }


    [Fact]
    public void FallBackAFixedTimeThatHappensTwiceIsDecidedOnceSoItCanOnlyEverMakeOneRun()
    {
        var schedule = BackupSchedule.Create(true, "30 1 * * *", "America/New_York", TimeSpan.FromHours(3), new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        var firstPass = Plan(schedule, new DateTimeOffset(2026, 11, 1, 5, 31, 0, TimeSpan.Zero), last: new DateTimeOffset(2026, 10, 31, 5, 30, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), firstPass.CreateRunFor);
        var secondPass = Plan(schedule, new DateTimeOffset(2026, 11, 1, 6, 31, 0, TimeSpan.Zero), last: new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero));
        Assert.Same(BackupSchedulePlan.Nothing, secondPass);
    }

    [Fact]
    public void SpringForwardAFixedTimeInsideTheGapRunsOnceAtTheFirstValidInstant()
    {
        var schedule = BackupSchedule.Create(true, "30 2 * * *", "America/New_York", TimeSpan.FromHours(3), new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var plan = Plan(schedule, new DateTimeOffset(2026, 3, 8, 7, 5, 0, TimeSpan.Zero), last: new DateTimeOffset(2026, 3, 7, 7, 30, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), plan.CreateRunFor);
    }

    private static BackupScheduleSet SetPlan(params BackupScheduleEntryFacts[] entries) =>
        BackupScheduleEvaluator.PlanSet(new BackupScheduleSetFacts(entries, true, BackupOverlapPolicy.Skip, true, null, At(10)));

    [Fact]
    public void CoincidingDueOccurrencesAcrossTypesAreOrderedFullThenDifferentialThenLog()
    {
        var set = SetPlan(
            new BackupScheduleEntryFacts(BackupTypes.TransactionLog, Hourly(TimeSpan.FromMinutes(30)), At(9)),
            new BackupScheduleEntryFacts(BackupTypes.Differential, Hourly(TimeSpan.FromMinutes(30)), At(9)),
            new BackupScheduleEntryFacts(BackupTypes.Full, Hourly(TimeSpan.FromMinutes(30)), At(9)));

        Assert.Equal([BackupTypes.Full, BackupTypes.Differential, BackupTypes.TransactionLog], set.Candidates.Select(candidate => candidate.BackupType));
        Assert.All(set.Candidates, candidate => Assert.Equal(At(10), candidate.ScheduledAt));
    }

    [Fact]
    public void EachEntryUsesItsOwnCronAndGrace()
    {
        var set = SetPlan(
            new BackupScheduleEntryFacts(BackupTypes.Full, Hourly(TimeSpan.FromMinutes(30)), At(9)),
            new BackupScheduleEntryFacts(BackupTypes.Differential, Hourly(TimeSpan.FromHours(5), cron: "0 */6 * * *"), new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero)),
            new BackupScheduleEntryFacts(BackupTypes.TransactionLog, Hourly(TimeSpan.FromMinutes(1), cron: "*/15 * * * *"), At(9, 45)));

        Assert.Equal((At(10), BackupTypes.Full), (set.Candidates[0].ScheduledAt, set.Candidates[0].BackupType));
        Assert.Equal((new DateTimeOffset(2026, 10, 5, 6, 0, 0, TimeSpan.Zero), BackupTypes.Differential), (set.Candidates[1].ScheduledAt, set.Candidates[1].BackupType));
        Assert.Equal((At(10), BackupTypes.TransactionLog), (set.Candidates[2].ScheduledAt, set.Candidates[2].BackupType));

        var expired = SetPlan(new BackupScheduleEntryFacts(BackupTypes.Differential, Hourly(TimeSpan.FromMinutes(5), cron: "0 */6 * * *"), new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero)));
        Assert.Empty(expired.Candidates);
        Assert.Equal(BackupOccurrenceOutcome.MissedGraceExpired, Assert.Single(expired.Resolutions).Outcome);
    }

    [Fact]
    public void ADisabledEntryDecidesNothingFiresWhileAnEnabledEntryStillFires()
    {
        var disabled = BackupSchedule.Create(false, "0 * * * *", "UTC", TimeSpan.FromMinutes(30), new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        var set = SetPlan(
            new BackupScheduleEntryFacts(BackupTypes.Full, Hourly(TimeSpan.FromMinutes(30)), At(9)),
            new BackupScheduleEntryFacts(BackupTypes.Differential, disabled, At(9)));

        Assert.Equal(BackupTypes.Full, Assert.Single(set.Candidates).BackupType);
        var disabledDecision = Assert.Single(set.Resolutions, resolution => resolution.BackupType == BackupTypes.Differential);
        Assert.Equal((BackupOccurrenceOutcome.JobDisabled, BackupOccurrenceReasons.ScheduleDisabled), (disabledDecision.Outcome, disabledDecision.Reason));
    }

    [Fact]
    public void AnEntryEffectiveFromAfterTheOccurrenceGatesItsFiring()
    {
        var set = SetPlan(new BackupScheduleEntryFacts(BackupTypes.Differential, Hourly(TimeSpan.FromMinutes(30), from: At(10, 30)), At(9)));
        Assert.Empty(set.Candidates);
        Assert.Empty(set.Resolutions);
    }
}
