using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Application.Backups;

public sealed record BackupScheduleRequest(bool? Enabled = null, string? CronExpression = null, string? TimeZone = null, double? MissedRunGraceSeconds = null);
public sealed record BackupScheduleView(bool Enabled, string CronExpression, string TimeZone, double MissedRunGraceSeconds, DateTimeOffset EffectiveFrom, DateTimeOffset? NextOccurrenceAt);
public sealed record BackupPlanEntryRequest(string BackupType, BackupScheduleRequest? Schedule = null);
public sealed record BackupPlanRequest(IReadOnlyList<BackupPlanEntryRequest> Entries, bool ConfirmNextFullIsAnchor = false, string? Version = null);
public sealed record BackupPlanEntryView(string BackupType, BackupScheduleView Schedule);
public sealed record BackupPlanView(IReadOnlyList<BackupPlanEntryView> Entries);
public sealed record BackupOccurrenceView(Guid Id, DateTimeOffset ScheduledAt, string BackupType, string Outcome, string Reason, Guid? RunId, DateTimeOffset DecidedAt, double DelaySeconds);

public sealed record BackupSweepReport(int JobsEvaluated, int RunsCreated, int RunsExpired, BackupScheduleReconciliation? Reconciliation, IReadOnlyList<Exception> Errors);

public sealed class BackupScheduleService(
    IBackupScheduleStore schedules, IBackupSchedulePlatformStore platformSchedules, IBackupRunStore runs, IBackupRunPlatformStore platformRuns, IBackupScheduleCoordinator coordinator, IBackupWorkSignal signal,
    TimeProvider time, BackupSchedulingOptions options, ILogger<BackupScheduleService> logger)
{
    public async Task<BackupScheduleEvaluation> EvaluateAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        var evaluation = await platformSchedules.EvaluateAsync(tenantId, jobId, time.GetUtcNow(), cancellationToken);
        if (evaluation.AgentToNotify is { } agent) await NotifyAsync(agent);
        await TrySynchronizeAsync(tenantId, jobId, cancellationToken);
        return evaluation;
    }

    public async Task SynchronizeAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        var job = await platformRuns.GetJobAsync(tenantId, jobId, cancellationToken);
        await coordinator.SynchronizeAsync(jobId, job is null ? null : TargetFor(job, time.GetUtcNow()), cancellationToken);
    }

    public async Task<bool> TrySynchronizeAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken)
    {
        try
        {
            await SynchronizeAsync(tenantId, jobId, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not update the scheduler wake-up for backup job {JobId}; reconciliation will repair it.", jobId);
            return false;
        }
    }

    public async Task<BackupSweepReport> SweepAsync(CancellationToken cancellationToken)
    {
        var errors = new List<Exception>();
        var evaluated = 0;
        var created = 0;
        var expired = 0;
        try { expired = await platformSchedules.ExpireUnclaimedRunsAsync(time.GetUtcNow(), options.SweepBatchSize, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException) { errors.Add(exception); }
        try
        {
            foreach (var due in await platformSchedules.FindDueJobsAsync(time.GetUtcNow(), options.SweepBatchSize, cancellationToken))
            {
                try
                {
                    var evaluation = await EvaluateAsync(due.TenantId, due.JobId, cancellationToken);
                    evaluated++;
                    if (evaluation.CreatedRunId is not null) created++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException) { errors.Add(exception); }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { errors.Add(exception); }
        BackupScheduleReconciliation? reconciliation = null;
        try { reconciliation = await ReconcileAsync(cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException) { errors.Add(exception); }
        return new BackupSweepReport(evaluated, created, expired, reconciliation, errors);
    }

    public async Task<BackupScheduleReconciliation> ReconcileAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var desired = (await platformSchedules.ListScheduledJobsAsync(cancellationToken)).Select(job => TargetFor(job, now)).OfType<BackupScheduleTarget>().ToArray();
        return await coordinator.ReconcileAsync(desired, cancellationToken);
    }

    public async Task<BackupJobView?> ChangePlanAsync(TenantId tenantId, Guid jobId, BackupPlanRequest? request, CancellationToken cancellationToken, UserId? actor = null)
    {
        var now = time.GetUtcNow();
        var job = await schedules.ModifyJobAsync(tenantId, jobId, target =>
        {
            var plan = ToPlanDomain(request, target, now, options);
            BackupPlan.EnsureSupportedTypes(target.Configuration.Engine, plan);
            if (request is not null && target.Configuration.CopyOnly && BackupPlan.IsChainPlan(plan))
            {
                if (!request.ConfirmNextFullIsAnchor)
                    throw new InvalidBackupScheduleException("copyOnly", "copy_only_confirmation_required",
                        "Enabling differential or log backups turns copy-only off and makes the next full the chain anchor; confirm it first.");
                target.Reconfigure(target.Configuration with { CopyOnly = false });
            }
            target.ChangePlan(plan);
        }, cancellationToken, actor, now, BackupVersion.Parse(request?.Version));
        if (job is null) return null;
        await TrySynchronizeAsync(tenantId, jobId, cancellationToken);
        return BackupOrchestrator.ToView(job, now);
    }

    public async Task<BackupJobView?> SetEnabledAsync(TenantId tenantId, Guid jobId, bool enabled, CancellationToken cancellationToken, UserId? actor = null)
    {
        var now = time.GetUtcNow();
        var job = await schedules.ModifyJobAsync(tenantId, jobId, target =>
        {
            if (enabled) target.Enable(now);
            else target.Disable();
        }, cancellationToken, actor, now);
        if (job is null) return null;
        await TrySynchronizeAsync(tenantId, jobId, cancellationToken);
        return BackupOrchestrator.ToView(job, now);
    }

    public async Task<bool> ArchiveAsync(TenantId tenantId, Guid jobId, CancellationToken cancellationToken, UserId actor)
    {
        var now = time.GetUtcNow();
        if (await schedules.ArchiveJobAsync(tenantId, jobId, actor, now, cancellationToken) is null) return false;
        await TrySynchronizeAsync(tenantId, jobId, cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<BackupOccurrenceView>?> ListOccurrencesAsync(TenantId tenantId, Guid jobId, int limit, CancellationToken cancellationToken)
    {
        if (await runs.GetJobAsync(tenantId, jobId, cancellationToken) is null) return null;
        return (await schedules.ListOccurrencesAsync(tenantId, jobId, limit, cancellationToken)).Select(ToView).ToArray();
    }

    public static BackupOccurrenceView ToView(BackupScheduleOccurrence occurrence) => new(occurrence.Id, occurrence.ScheduledAt, occurrence.BackupType, occurrence.Outcome.ToString(),
        occurrence.Reason, occurrence.RunId, occurrence.DecidedAt, Math.Max(0, (occurrence.DecidedAt - occurrence.ScheduledAt).TotalSeconds));

    public static BackupScheduleTarget? TargetFor(BackupJob job, DateTimeOffset now)
    {
        if (!job.Enabled) return null;
        var entries = job.Plan.Where(entry => entry.Schedule.Enabled).ToArray();
        if (entries.Length == 0 || BackupPlan.NextOccurrence(entries, now) is not { } next) return null;
        var fingerprint = string.Join("|", entries.OrderBy(entry => BackupPlan.Priority(entry.BackupType))
            .Select(entry => entry.BackupType + ":" + entry.Schedule.Fingerprint));
        return new BackupScheduleTarget(job.TenantId, job.Id, fingerprint, next);
    }

    public static BackupSchedule ToDomain(BackupScheduleRequest request, BackupSchedule? existing, DateTimeOffset now, BackupSchedulingOptions options)
    {
        var grace = request.MissedRunGraceSeconds is { } seconds
            ? double.IsFinite(seconds) && seconds is >= 0 and <= 31_536_000
                ? TimeSpan.FromSeconds(seconds)
                : throw new InvalidBackupScheduleException("missedRunGraceSeconds", "invalid_grace", "The missed-run grace period must be between 1 minute and 7 days.")
            : existing?.MissedRunGracePeriod ?? options.DefaultMissedRunGrace;
        var enabled = request.Enabled ?? existing?.Enabled ?? true;
        var cron = request.CronExpression ?? existing?.CronExpression ?? BackupPlan.DefaultCron;
        var zone = request.TimeZone ?? existing?.TimeZoneId ?? BackupPlan.DefaultTimeZone;
        return existing is null
            ? BackupSchedule.Create(enabled, cron, zone, grace, now, options.AllowSecondPrecisionCron)
            : existing.Change(enabled, cron, zone, grace, now, options.AllowSecondPrecisionCron);
    }

    public static IReadOnlyList<BackupPlanEntry> ToPlanDomain(BackupPlanRequest? request, BackupJob? existing, DateTimeOffset now, BackupSchedulingOptions options)
    {
        if (request is null) return existing?.Plan.ToArray() ?? [BackupPlan.DefaultFull(now)];
        var entries = new List<BackupPlanEntry>();
        foreach (var item in request.Entries)
        {
            if (!BackupTypes.IsKnown(item.BackupType)) throw new InvalidBackupScheduleException("plan", "unknown_type", "The plan names an unknown backup type.");
            var current = existing?.Entry(item.BackupType);
            var schedule = item.Schedule ?? new BackupScheduleRequest();
            if (schedule.CronExpression is null && current is null) schedule = schedule with { CronExpression = BackupPlan.DefaultCronFor(item.BackupType) };
            var enabled = schedule.Enabled ?? (item.BackupType == BackupTypes.Full ? true : current?.Schedule.Enabled ?? false);
            entries.Add(BackupPlanEntry.Create(item.BackupType, ToDomain(schedule with { Enabled = enabled }, current?.Schedule, now, options)));
        }
        BackupPlan.EnsureValid(entries);
        return entries;
    }

    public static BackupPlanView ToView(BackupJob job, DateTimeOffset now) =>
        new(job.Plan.OrderBy(entry => Array.IndexOf(BackupPlan.Types, entry.BackupType)).Select(entry => new BackupPlanEntryView(entry.BackupType, ToView(job, entry.Schedule, now))).ToArray());

    private static BackupScheduleView ToView(BackupJob job, BackupSchedule schedule, DateTimeOffset now) => new(schedule.Enabled, schedule.CronExpression,
        schedule.TimeZoneId, schedule.MissedRunGracePeriod.TotalSeconds, schedule.EffectiveFrom,
        job.Enabled && schedule.Enabled ? schedule.NextOccurrenceAfter(now) : null);

    private async Task NotifyAsync(AgentId agent)
    {
        try { await signal.WorkAvailableAsync(agent, CancellationToken.None); }
        catch (Exception exception) { logger.LogWarning(exception, "Scheduled backup hint delivery failed; durable polling remains authoritative."); }
    }
}
