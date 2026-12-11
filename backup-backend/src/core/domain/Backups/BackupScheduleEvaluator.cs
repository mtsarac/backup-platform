namespace BackupPlatform.Domain.Backups;

public sealed record BackupScheduleFacts(
    BackupSchedule Schedule, bool JobEnabled, BackupOverlapPolicy OverlapPolicy, DateTimeOffset? LastRecordedOccurrence,
    bool AgentAvailable, Guid? ActiveRunId, DateTimeOffset Now);

public sealed record OccurrenceResolution(DateTimeOffset ScheduledAt, BackupOccurrenceOutcome Outcome, string Reason, Guid? RunId = null);

public sealed record BackupSchedulePlan(IReadOnlyList<OccurrenceResolution> Resolutions, DateTimeOffset? CreateRunFor, DateTimeOffset? Deferred)
{
    public static BackupSchedulePlan Nothing { get; } = new([], null, null);
}

public static class BackupScheduleEvaluator
{
    public static readonly TimeSpan Lookback = BackupSchedule.MaximumGracePeriod;
    public const int MaximumResolutionsPerEvaluation = 25;

    public static BackupSchedulePlan Plan(BackupScheduleFacts facts)
    {
        var (schedule, jobEnabled, overlap, last, agentAvailable, activeRunId, now) = facts;
        var floor = now - Lookback;
        var after = last is { } recorded && recorded > floor ? recorded : floor;
        var due = new Queue<DateTimeOffset>(MaximumResolutionsPerEvaluation + 1);
        foreach (var occurrence in schedule.OccurrencesBetween(after, now))
        {
            if (due.Count == MaximumResolutionsPerEvaluation + 1) due.Dequeue();
            due.Enqueue(occurrence);
        }
        if (due.Count == 0) return BackupSchedulePlan.Nothing;

        var instants = due.ToArray();
        var latest = instants[^1];
        var earlier = instants[..^1];
        var grace = schedule.MissedRunGracePeriod;
        var resolutions = new List<OccurrenceResolution>(instants.Length);

        if (!jobEnabled || !schedule.Enabled)
        {
            resolutions.Add(new OccurrenceResolution(latest, BackupOccurrenceOutcome.JobDisabled, jobEnabled ? BackupOccurrenceReasons.ScheduleDisabled : BackupOccurrenceReasons.JobDisabled));
            return new BackupSchedulePlan(resolutions, null, null);
        }

        if (now - latest > grace)
        {
            var reason = agentAvailable ? BackupOccurrenceReasons.GraceElapsed : BackupOccurrenceReasons.AgentUnavailable;
            resolutions.AddRange(instants.Select(instant => new OccurrenceResolution(instant, BackupOccurrenceOutcome.MissedGraceExpired, reason)));
            return new BackupSchedulePlan(resolutions, null, null);
        }

        resolutions.AddRange(earlier.Select(instant => now - instant > grace
            ? new OccurrenceResolution(instant, BackupOccurrenceOutcome.MissedGraceExpired, agentAvailable ? BackupOccurrenceReasons.GraceElapsed : BackupOccurrenceReasons.AgentUnavailable)
            : new OccurrenceResolution(instant, BackupOccurrenceOutcome.MissedSuperseded, BackupOccurrenceReasons.SupersededByLater)));

        if (overlap == BackupOverlapPolicy.Skip && activeRunId is { } blocking)
        {
            resolutions.Add(new OccurrenceResolution(latest, BackupOccurrenceOutcome.SkippedOverlap, BackupOccurrenceReasons.ActiveRun, blocking));
            return new BackupSchedulePlan(resolutions, null, null);
        }
        return agentAvailable
            ? new BackupSchedulePlan(resolutions, latest, null)
            : new BackupSchedulePlan(resolutions, null, latest);
    }

    public static bool HasDueOccurrence(BackupSchedule schedule, DateTimeOffset? lastRecordedOccurrence, DateTimeOffset now)
    {
        var floor = now - Lookback;
        var after = lastRecordedOccurrence is { } recorded && recorded > floor ? recorded : floor;
        return schedule.OccurrencesBetween(after, now).Any();
    }
}
