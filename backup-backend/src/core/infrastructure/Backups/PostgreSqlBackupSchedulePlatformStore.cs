using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlBackupSchedulePlatformStore(DbContextOptions<PlatformDbContext> options, IBackupAdmissionPolicy admission, AgentConnectivityOptions? connectivity = null, FeatureFlags? flags = null) : IBackupSchedulePlatformStore
{
    private readonly AgentConnectivityOptions _connectivity = connectivity ?? new AgentConnectivityOptions();

    public async Task<BackupScheduleEvaluation> EvaluateAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var evaluation = await EvaluateOnceAsync(tenantId, jobId, now, cancellationToken);
                if (evaluation is not null) return evaluation;
            }
            catch (DbUpdateException exception) when (BackupRunQueries.IsUniqueViolation(exception) && attempt < 2)
            {
            }
        }
    }

    private async Task<BackupScheduleEvaluation?> EvaluateOnceAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var owner = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && job.Id == jobId).Select(job => job.AgentId).SingleOrDefaultAsync(cancellationToken);
        if (owner is null) return BackupScheduleEvaluation.Missing;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, tenantId, owner, cancellationToken)) return BackupScheduleEvaluation.Missing;
        var job = await context.BackupJobs.SingleOrDefaultAsync(job => job.TenantId == tenantId && job.Id == jobId, cancellationToken);
        if (job is null) return BackupScheduleEvaluation.Missing;
        if (job.AgentId != owner) return null;
        if (await context.Tenants.AnyAsync(tenant => tenant.Id == tenantId && tenant.DeletionRequestedAt != null, cancellationToken))
            return new BackupScheduleEvaluation([], null, null, false);

        var lasts = await context.BackupScheduleOccurrences.Where(occurrence => occurrence.TenantId == tenantId && occurrence.JobId == jobId)
            .GroupBy(occurrence => occurrence.BackupType)
            .Select(group => new { BackupType = group.Key, Last = group.Max(occurrence => (DateTimeOffset?)occurrence.ScheduledAt) })
            .ToDictionaryAsync(item => item.BackupType, item => item.Last, cancellationToken);
        var active = job.OverlapPolicy == BackupOverlapPolicy.Skip ? await BackupRunQueries.ActiveRunIdAsync(context, tenantId, jobId, null, cancellationToken) : null;
        var agentAvailable = await AgentAvailableAsync(context, tenantId, owner, now, cancellationToken);
        var set = BackupScheduleEvaluator.PlanSet(new BackupScheduleSetFacts(
            job.Plan.Select(entry => new BackupScheduleEntryFacts(entry.BackupType, entry.Schedule, lasts.GetValueOrDefault(entry.BackupType))).ToArray(),
            job.Enabled, job.OverlapPolicy, agentAvailable, active, now));
        if (set.Resolutions.Count == 0 && set.Candidates.Count == 0) return new BackupScheduleEvaluation([], null, null, false);

        var recorded = new List<BackupScheduleOccurrence>();
        foreach (var resolution in set.Resolutions)
        {
            recorded.Add(new BackupScheduleOccurrence(Guid.NewGuid(), tenantId, jobId, resolution.BackupType, resolution.ScheduledAt,
                resolution.Outcome, resolution.Reason, resolution.RunId, now));
        }
        BackupRun? run = null;
        foreach (var candidate in set.Candidates)
        {
            if (run is not null)
            {
                if (job.OverlapPolicy == BackupOverlapPolicy.Skip)
                    recorded.Add(new BackupScheduleOccurrence(Guid.NewGuid(), tenantId, jobId, candidate.BackupType, candidate.ScheduledAt,
                        BackupOccurrenceOutcome.SkippedOverlap, BackupOccurrenceReasons.ActiveRun, run.Id, now));
                continue;
            }
            if (!agentAvailable) break;
            var entry = job.Entry(candidate.BackupType)!;
            var eligibility = await BackupRunEligibility.DecideForScheduledOccurrenceAsync(context, job, candidate.BackupType, cancellationToken);
            if (eligibility.Outcome == BackupRunAdmissionOutcome.NoChainSkipped)
            {
                recorded.Add(new BackupScheduleOccurrence(Guid.NewGuid(), tenantId, jobId, candidate.BackupType, candidate.ScheduledAt,
                    BackupOccurrenceOutcome.SkippedNoChain, eligibility.Code!, null, now));
                continue;
            }
            if (!eligibility.IsAdmitted)
            {
                recorded.Add(new BackupScheduleOccurrence(Guid.NewGuid(), tenantId, jobId, candidate.BackupType, candidate.ScheduledAt,
                    BackupOccurrenceOutcome.AdmissionDenied, eligibility.Code!, null, now));
                continue;
            }
            var runId = Guid.NewGuid();
            var target = await StorageTargetGate.ForNewRunAsync(context, tenantId, owner, job.Configuration, now, cancellationToken, flags);
            var decision = target.Allowed
                ? await BackupAdmissionGate.AdmitAsync(admission, context, new BackupAdmissionRequest(tenantId, jobId, runId, BackupTriggerTypes.Scheduled, now) { Configuration = target.Configuration }, cancellationToken)
                : BackupAdmissionDecision.Denied(target.DenialCode!);
            if (!decision.Allowed)
            {
                recorded.Add(new BackupScheduleOccurrence(Guid.NewGuid(), tenantId, jobId, candidate.BackupType, candidate.ScheduledAt,
                    BackupOccurrenceOutcome.AdmissionDenied, decision.DenialCode!, null, now));
                continue;
            }
            run = BackupRun.ForScheduledOccurrence(runId, job, entry, candidate.ScheduledAt, now, target.Configuration);
            run.QueueFirstAttempt(Guid.NewGuid(), now);
            context.BackupRuns.Add(run);
            context.RecordAudit(AuditEvent.Record(
                now, UserId.System, AuditActorKind.System, AuditActions.BackupRunTriggered, tenantId,
                "backup_run", run.Id.ToString("D"),
                new Dictionary<string, object?> { ["jobId"] = jobId.ToString("D"), ["runId"] = run.Id.ToString("D"), ["trigger"] = "Scheduled", ["backupType"] = candidate.BackupType, ["result"] = "started", ["scheduledFor"] = candidate.ScheduledAt, ["attemptId"] = run.CurrentAttempt.Id.ToString("D") }));
            recorded.Add(new BackupScheduleOccurrence(Guid.NewGuid(), tenantId, jobId, candidate.BackupType, candidate.ScheduledAt,
                BackupOccurrenceOutcome.RunCreated, BackupOccurrenceReasons.RunCreated, run.Id, now));
        }
        context.BackupScheduleOccurrences.AddRange(recorded);
        foreach (var occurrence in recorded)
            context.RecordAudit(AuditEvent.Record(
                now, UserId.System, AuditActorKind.System, AuditActions.BackupScheduleOccurrenceDecided, tenantId,
                "backup_schedule_occurrence", occurrence.Id.ToString("D"),
                new Dictionary<string, object?>
                {
                    ["jobId"] = jobId.ToString("D"), ["backupType"] = occurrence.BackupType, ["runId"] = occurrence.RunId?.ToString("D"),
                    ["scheduledFor"] = occurrence.ScheduledAt, ["result"] = occurrence.Outcome.ToString(),
                    ["reason"] = occurrence.Outcome == BackupOccurrenceOutcome.AdmissionDenied
                        ? BackupAdmissionDenialCodes.IsKnown(occurrence.Reason) ? occurrence.Reason : "unknown_denial"
                        : occurrence.Outcome.ToString()
                }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            if (run is not null) await BackupAdmissionGate.ReleaseAfterFailureAsync(admission, tenantId, run.Id);
            throw;
        }
        return new BackupScheduleEvaluation(recorded, run?.Id, run?.AgentId, !agentAvailable && set.Candidates.Count > 0);
    }

    public async Task<IReadOnlyList<ScheduledJobReference>> FindDueJobsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var entries = await context.BackupJobs.AsNoTracking()
            .Where(job => job.Enabled
                && !context.Tenants.Any(tenant => tenant.Id == job.TenantId && tenant.DeletionRequestedAt != null))
            .SelectMany(job => job.Plan
                .Where(entry => entry.Schedule.Enabled)
                .Select(entry => new
                {
                    job.TenantId,
                    job.AgentId,
                    job.Id,
                    entry.Schedule,
                    Last = context.BackupScheduleOccurrences
                        .Where(occurrence => occurrence.TenantId == job.TenantId
                            && occurrence.JobId == job.Id
                            && occurrence.BackupType == entry.BackupType)
                        .OrderByDescending(occurrence => occurrence.ScheduledAt)
                        .Select(occurrence => (DateTimeOffset?)occurrence.ScheduledAt)
                        .FirstOrDefault()
                }))
            .ToListAsync(cancellationToken);
        var due = entries
            .Where(entry => BackupScheduleEvaluator.HasDueOccurrence(entry.Schedule, entry.Last, now))
            .DistinctBy(entry => entry.Id)
            .ToArray();
        var startable = new HashSet<Guid>();
        foreach (var candidate in due)
            if (await AgentAvailableAsync(context, candidate.TenantId, candidate.AgentId, now, cancellationToken)) startable.Add(candidate.Id);
        return due.OrderBy(candidate => startable.Contains(candidate.Id) ? 0 : 1).ThenBy(candidate => candidate.Id).Take(Math.Clamp(limit, 1, 1000))
            .Select(candidate => new ScheduledJobReference(candidate.TenantId, candidate.Id)).ToArray();
    }

    public async Task<IReadOnlyList<BackupJob>> ListScheduledJobsAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.BackupJobs.AsNoTracking().Where(job => job.Enabled && job.Plan.Any(entry => entry.Schedule.Enabled)
            && !context.Tenants.Any(tenant => tenant.Id == job.TenantId && tenant.DeletionRequestedAt != null)).ToListAsync(cancellationToken);
    }

    public async Task<int> ExpireUnclaimedRunsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        await using var scan = PlatformOperationsDbContext.Create(options);
        var stale = await scan.BackupRuns.AsNoTracking().Where(run => run.Status == BackupStatus.Pending && run.CurrentAttemptNumber == 1 && run.ClaimDeadline != null && run.ClaimDeadline < now)
            .OrderBy(run => run.ClaimDeadline).ThenBy(run => run.Id).Take(Math.Clamp(limit, 1, 1000))
            .Select(run => new { run.TenantId, run.AgentId, run.Id }).ToListAsync(cancellationToken);
        var expired = 0;
        foreach (var candidate in stale)
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            if (!await BackupRunQueries.LockAgentAsync(context, candidate.TenantId, candidate.AgentId, cancellationToken)) continue;
            var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == candidate.TenantId && run.Id == candidate.Id && run.AgentId == candidate.AgentId, cancellationToken);
            if (run is null) continue;
            var wasTerminal = run.IsTerminal;
            var attemptWasTerminal = run.CurrentAttempt.IsTerminal;
            if (!run.ExpireUnclaimed(now)) continue;
            BackupAudit.RecordCompletion(context, run, wasTerminal, attemptWasTerminal, now);
            try { await context.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateConcurrencyException) { continue; }
            await transaction.CommitAsync(cancellationToken);
            expired++;
        }
        return expired;
    }

    private async Task<bool> AgentAvailableAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!await context.Agents.AnyAsync(agent => agent.TenantId == tenantId && agent.Id == agentId && agent.Status == AgentStatus.Active, cancellationToken)) return false;
        var lastSeen = await context.AgentConnectivity.AsNoTracking().Where(record => record.TenantId == tenantId && record.AgentId == agentId)
            .Select(record => (DateTimeOffset?)record.LastSeenAt).SingleOrDefaultAsync(cancellationToken);
        return AgentConnectivityEvaluator.Evaluate(lastSeen, now, _connectivity.OfflineTimeout) == AgentConnectivityState.Online;
    }
}
