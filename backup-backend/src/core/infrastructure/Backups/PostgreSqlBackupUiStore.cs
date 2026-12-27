using System.Linq.Expressions;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Lists;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Application.Restores;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Infrastructure.Restores;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

public sealed class PostgreSqlBackupUiStore(DbContextOptions<PlatformDbContext> options, ITenantContext tenant) : IBackupUiStore
{
    private sealed class HistoryRow
    {
        public required Guid Id { get; init; }
        public required bool IsRun { get; init; }
        public required DateTimeOffset At { get; init; }
        public required string BackupType { get; init; }
        public required string Result { get; init; }
        public string? ReasonCode { get; init; }
        public long? SizeBytes { get; init; }
        public Guid? RunId { get; init; }
    }

    private static readonly SortMap<HistoryRow> HistorySorts = SortMap<HistoryRow>.Create()
        .Date("at", row => row.At)
        .Text("backupType", row => row.BackupType)
        .Text("result", row => row.Result);

    public async Task<BackupJobHistoryPage> ListJobHistoryAsync(TenantId tenantId, Guid jobId, BackupJobHistoryQuery filter, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        var runs = context.BackupRuns.AsNoTracking().Where(run => run.TenantId == tenantId && run.JobId == jobId
                && (filter.Type == null || run.BackupType == filter.Type))
            .Select(RunHistoryProjection(context, tenantId));
        var occurrences = context.BackupScheduleOccurrences.AsNoTracking().Where(occurrence => occurrence.TenantId == tenantId
                && occurrence.JobId == jobId && occurrence.Outcome != BackupOccurrenceOutcome.RunCreated
                && (filter.Type == null || occurrence.BackupType == filter.Type))
            .Select(occurrence => new HistoryRow
            {
                Id = occurrence.Id,
                IsRun = false,
                At = occurrence.ScheduledAt,
                BackupType = occurrence.BackupType,
                Result = occurrence.Outcome == BackupOccurrenceOutcome.SkippedOverlap ? "SkippedOverlap" : occurrence.Outcome == BackupOccurrenceOutcome.MissedGraceExpired ? "MissedGraceExpired" : occurrence.Outcome == BackupOccurrenceOutcome.MissedSuperseded ? "MissedSuperseded" : occurrence.Outcome == BackupOccurrenceOutcome.JobDisabled ? "JobDisabled" : occurrence.Outcome == BackupOccurrenceOutcome.AdmissionDenied ? "AdmissionDenied" : "SkippedNoChain",
                ReasonCode = occurrence.Reason,
                SizeBytes = null,
                RunId = occurrence.RunId
            });
        IQueryable<HistoryRow> rows = filter.Result is null ? runs.Concat(occurrences)
            : BackupJobHistoryResults.Run.Contains(filter.Result) ? runs.Where(row => row.Result == filter.Result)
            : occurrences.Where(row => row.Result == filter.Result);
        var page = await rows.ApplySort(HistorySorts, filter.List, "at", row => row.Id).ToPagedResultAsync(filter.List, cancellationToken);
        var runIds = page.Items.Where(row => row.IsRun).Select(row => row.Id).ToArray();
        var skippedByRun = runIds.Length == 0
            ? new Dictionary<Guid, BackupSkippedFiles?>()
            : await context.BackupRuns.AsNoTracking()
                .Where(run => run.TenantId == tenantId && runIds.Contains(run.Id) && run.SkippedFiles != null)
                .Select(run => new { run.Id, run.SkippedFiles })
                .ToDictionaryAsync(run => run.Id, run => run.SkippedFiles, cancellationToken);
        return new([.. page.Items.Select(row => new BackupJobHistoryItem(row.Id, row.IsRun, row.At, row.BackupType, row.Result, row.ReasonCode, row.SizeBytes, row.RunId,
            row.IsRun && skippedByRun.TryGetValue(row.Id, out var skipped) ? skipped.ToView() : null))],
            page.TotalCount, page.Page, page.PageSize);
    }
    private static Expression<Func<BackupRun, HistoryRow>> RunHistoryProjection(PlatformDbContext context, TenantId tenantId)
    {
        Expression<Func<BackupRun, HistoryRow>> template = run => new HistoryRow
        {
            Id = run.Id,
            IsRun = true,
            At = run.CreatedAt,
            BackupType = run.BackupType,
            Result = "Paused",
            ReasonCode = run.TerminalReason,
            SizeBytes = run.Status != BackupStatus.Succeeded ? null : context.BackupArtifacts.Where(artifact => artifact.TenantId == tenantId
                && context.BackupRunAttempts.Any(attempt => attempt.Id == artifact.AttemptId && attempt.RunId == run.Id && attempt.Number == run.CurrentAttemptNumber)).Max(artifact => (long?)artifact.SizeBytes),
            RunId = run.Id
        };
        var init = (MemberInitExpression)template.Body;
        var result = init.Bindings.OfType<MemberAssignment>().Single(binding => binding.Member.Name == nameof(HistoryRow.Result));
        var bindings = init.Bindings.Select(binding => binding == result
            ? Expression.Bind(result.Member, Expression.Invoke(BackupRunQueries.RunResult, template.Parameters[0]))
            : binding);
        return Expression.Lambda<Func<BackupRun, HistoryRow>>(Expression.MemberInit(init.NewExpression, bindings), template.Parameters);
    }

    public async Task<IReadOnlyList<BackupJobView>> ListJobsAsync(TenantId tenantId, DateTimeOffset now, bool includeArchived, CancellationToken cancellationToken, bool? enabled = null)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return await ReadJobsAsync(context, tenantId, null, includeArchived, enabled, now, cancellationToken);
    }

    public async Task<BackupJobView?> GetJobAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        return (await ReadJobsAsync(context, tenantId, jobId, true, null, now, cancellationToken)).SingleOrDefault();
    }

    private sealed class RunRow
    {
        public required Guid Id { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? StartedAt { get; init; }
        public required BackupStatus Status { get; init; }
        public string? JobName { get; init; }
        public string? Computer { get; init; }
        public string? Database { get; init; }
        public TimeSpan? Duration { get; init; }
        public long? Size { get; init; }
    }

    private static readonly SortMap<RunRow> RunSorts = SortMap<RunRow>.Create()
        .Date("createdAt", row => row.CreatedAt)
        .Date("startedAt", row => row.StartedAt)
        .Ordinal("status", row => row.Status,
            BackupStatus.AgentLost, BackupStatus.Leased, BackupStatus.Succeeded, BackupStatus.Failed, BackupStatus.Running, BackupStatus.Paused,
            BackupStatus.Cancelled, BackupStatus.Pending, BackupStatus.RetryPending)
        .Text("jobName", row => row.JobName)
        .Text("computer", row => row.Computer)
        .Value("duration", row => row.Duration)
        .Value("size", row => row.Size);

    public async Task<BackupRunPage> ListRunsAsync(TenantId tenantId, BackupRunQuery filter, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        var rows = Filter(context.BackupRuns.AsNoTracking().Where(run => run.TenantId == tenantId), filter).Select(run => new RunRow
        {
            Id = run.Id, CreatedAt = run.CreatedAt, StartedAt = run.StartedAt, Status = run.Status, Database = run.Configuration.Database,
            JobName = context.BackupJobs.Where(job => job.TenantId == tenantId && job.Id == run.JobId).Select(job => job.Name).FirstOrDefault(),
            Computer = context.Agents.Where(agent => agent.TenantId == tenantId && agent.Id == run.AgentId).Select(agent => agent.HostName).FirstOrDefault(),
            Duration = run.CompletedAt - run.StartedAt,
            Size = run.Status != BackupStatus.Succeeded ? null : context.BackupArtifacts.Where(artifact => artifact.TenantId == tenantId
                && context.BackupRunAttempts.Any(attempt => attempt.Id == artifact.AttemptId && attempt.RunId == run.Id && attempt.Number == run.CurrentAttemptNumber)).Max(artifact => (long?)artifact.SizeBytes)
        });
        var page = await rows
            .ApplySearch(filter.List, row => row.JobName, row => row.Database, row => row.Computer)
            .ApplySort(RunSorts, filter.List, "createdAt", row => row.Id)
            .ToPagedResultAsync(filter.List, cancellationToken);
        var ids = page.Items.Select(row => row.Id).ToArray();
        var loaded = (await BackupRunQueries.Runs(context).AsNoTracking().Where(run => run.TenantId == tenantId && ids.Contains(run.Id)).ToListAsync(cancellationToken)).ToDictionary(run => run.Id);
        return new(await RunViewsAsync(context, tenantId, [.. ids.Select(id => loaded[id])], cancellationToken), page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<BackupRunView?> GetRunAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        var run = await BackupRunQueries.Runs(context).AsNoTracking().SingleOrDefaultAsync(run => run.TenantId == tenantId && run.Id == runId, cancellationToken);
        if (run is null) return null;
        var view = (await RunViewsAsync(context, tenantId, [run], cancellationToken)).Single();
        return view with { Chain = await RunChainAsync(context, tenantId, run, cancellationToken) };
    }

    private static async Task<BackupRunChainView?> RunChainAsync(PlatformDbContext context, TenantId tenantId, BackupRun run, CancellationToken cancellationToken)
    {
        var chainId = run.Attempts.SelectMany(attempt => attempt.Artifacts)
            .Select(artifact => artifact.ChainId).FirstOrDefault(id => id is not null);
        if (chainId is not { } id) return null;
        var chain = await context.BackupChains.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TenantId == tenantId && item.Id == id, cancellationToken);
        if (chain is null) return null;
        var members = await (from artifact in context.BackupArtifacts.AsNoTracking()
                             where artifact.TenantId == tenantId && artifact.ChainId == chain.Id
                             join attempt in context.BackupRunAttempts.AsNoTracking() on artifact.AttemptId equals attempt.Id
                             orderby artifact.CreatedAt, artifact.Id
                             select new BackupRunChainMemberView(attempt.RunId, artifact.Id, artifact.BackupType, artifact.CreatedAt, artifact.SizeBytes, artifact.FirstLsn, artifact.LastLsn))
            .ToListAsync(cancellationToken);
        return new BackupRunChainView(chain.Id, chain.AdmissionState.ToString(), chain.BrokenReason, members);
    }

    public async Task<BackupDashboardView> GetDashboardAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        var jobs = (await ReadJobsAsync(context, tenantId, null, false, null, now, cancellationToken)).Where(job => !job.AgentRevoked).ToList();
        var runs = context.BackupRuns.AsNoTracking().Where(run => run.TenantId == tenantId);
        var since = now.AddHours(-24);
        var active = await runs.CountAsync(run => run.Status == BackupStatus.Pending || run.Status == BackupStatus.Leased || run.Status == BackupStatus.Running || run.Status == BackupStatus.RetryPending || run.Status == BackupStatus.Paused, cancellationToken);
        var failed = await runs.CountAsync(run => run.CompletedAt >= since && (run.Status == BackupStatus.Failed || run.Status == BackupStatus.AgentLost), cancellationToken);
        var successful = await runs.Where(run => run.CompletedAt >= since && run.Status == BackupStatus.Succeeded)
            .Select(run => new
            {
                run.Configuration,
                VerifiedReplicas = run.Attempts.Where(attempt => attempt.Number == run.CurrentAttemptNumber)
                    .SelectMany(attempt => attempt.DestinationOutcomes).Count(outcome => outcome.State == BackupDestinationStates.Verified)
            }).ToListAsync(cancellationToken);
        var replicationInsufficient = successful.Count(run => run.Configuration.RequiredVerifiedReplicaCount > 1 &&
            run.VerifiedReplicas < run.Configuration.RequiredVerifiedReplicaCount);
        var artifacts = context.BackupArtifacts.AsNoTracking().Where(artifact => artifact.TenantId == tenantId);
        var total = await artifacts.CountAsync(cancellationToken);
        var running = await runs.CountAsync(run => run.Status == BackupStatus.Running, cancellationToken);
        var retryPending = await runs.CountAsync(run => run.Status == BackupStatus.RetryPending, cancellationToken);
        var cancellationRequested = await runs.CountAsync(run => run.CancellationRequestedAt != null && (run.Status == BackupStatus.Leased || run.Status == BackupStatus.Running), cancellationToken);
        var storageFailed = await runs.CountAsync(run => run.CompletedAt >= since &&
            (run.TerminalReason == BackupFailureCodes.StorageWriteFailed || run.TerminalReason == BackupFailureCodes.StorageUnavailable || run.TerminalReason == BackupFailureCodes.ReplicaVerificationFailed), cancellationToken);
        var size = await artifacts.Where(artifact => artifact.Replicas.Any(replica => replica.Status != BackupReplicaStatus.Deleted)).SumAsync(artifact => (long?)artifact.SizeBytes, cancellationToken) ?? 0;
        var pending = await artifacts.CountAsync(artifact => artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeletePending || replica.Status == BackupReplicaStatus.Deleting), cancellationToken);
        var deleteFailed = await artifacts.CountAsync(artifact => artifact.Replicas.Any(replica => replica.Status == BackupReplicaStatus.DeleteFailed), cancellationToken);
        var recent = await BackupRunQueries.Runs(context).AsNoTracking().Where(run => run.TenantId == tenantId)
            .OrderByDescending(run => run.CreatedAt).ThenBy(run => run.Id).Take(8).ToListAsync(cancellationToken);
        return new(new(jobs.Count, jobs.Count(job => job.Enabled), jobs.Count(job => job.Enabled && job.Plan is { } plan && plan.Entries.Any(entry => entry.BackupType == BackupTypes.Full && entry.Schedule.Enabled))),
            new(active, failed, successful.Count, running, retryPending, cancellationRequested, storageFailed, replicationInsufficient), new(total, size, pending, deleteFailed), await RunViewsAsync(context, tenantId, recent, cancellationToken),
            jobs.Where(job => job.NextOccurrenceAt is not null).OrderBy(job => job.NextOccurrenceAt).Take(5).ToArray());
    }

    public async Task<BackupHealthTimelineView> GetHealthTimelineAsync(TenantId tenantId, TimeZoneInfo zone, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = new PlatformDbContext(options, tenant);
        var jobs = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && job.ArchivedAt == null
                && !context.Agents.Any(agent => agent.TenantId == tenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked))
            .OrderBy(job => job.Name).ThenBy(job => job.Id).Select(job => new HealthTimelineJobRow(job.Id, job.Name, job.CreatedAt)).ToListAsync(cancellationToken);
        var since = BackupHealthTimeline.RunsSince(now);
        var runs = await context.BackupRuns.AsNoTracking().Where(run => run.TenantId == tenantId && run.CreatedAt >= since)
            .Select(run => new HealthTimelineRunRow(run.JobId, run.CreatedAt, run.Status)).ToListAsync(cancellationToken);
        return new(zone.Id, BackupHealthTimeline.Build(zone, now, jobs, runs));
    }

    private static IQueryable<BackupRun> Filter(IQueryable<BackupRun> query, BackupRunQuery filter)
    {
        if (filter.JobId is { } jobId) query = query.Where(run => run.JobId == jobId);
        if (filter.AgentId is { } agentId) query = query.Where(run => run.AgentId == new AgentId(agentId));
        if (filter.Status is { } status)
        {
            if (status == "CancellationRequested")
                query = query.Where(BackupRunQueries.IsCancellationRequested);
            else
            {
                var parsed = Enum.Parse<BackupStatus>(status, true);
                query = query.Where(run => run.Status == parsed).Where(BackupRunQueries.IsNotCancellationRequested);
            }
        }
        if (filter.From is { } from) query = query.Where(run => run.CreatedAt >= from);
        if (filter.To is { } to) query = query.Where(run => run.CreatedAt <= to);
        if (filter.Trigger == "Retry") query = query.Where(run => run.CurrentAttemptNumber > 1);
        else if (filter.Trigger is { } trigger) query = query.Where(run => run.TriggerType == trigger);
        return query;
    }

    private static async Task<IReadOnlyList<BackupJobView>> ReadJobsAsync(PlatformDbContext context, TenantId tenantId, Guid? jobId, bool includeArchived, bool? enabled, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var query = context.BackupJobs.AsNoTracking()
            .Where(job => job.TenantId == tenantId && (jobId == null || job.Id == jobId) && (includeArchived || job.ArchivedAt == null));
        if (enabled is true)
            query = query.Where(job => job.Enabled && !context.Agents.Any(agent => agent.TenantId == tenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked));
        else if (enabled is false)
            query = query.Where(job => !job.Enabled || context.Agents.Any(agent => agent.TenantId == tenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked));
        var rows = await query
            .OrderBy(job => job.Name).ThenBy(job => job.Id).Select(job => new
            {
                Job = job,
                Version = EF.Property<uint>(job, "xmin").ToString(),
                AgentName = context.Agents.Where(agent => agent.TenantId == tenantId && agent.Id == job.AgentId).Select(agent => agent.HostName).FirstOrDefault(),
                AgentRevoked = context.Agents.Any(agent => agent.TenantId == tenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked),
                LastRun = context.BackupRuns.Where(run => run.TenantId == tenantId && run.JobId == job.Id).OrderByDescending(run => run.CreatedAt).ThenBy(run => run.Id)
                    .Select(run => new { run.Id, run.Status, run.CreatedAt, run.StartedAt, run.CompletedAt, run.TerminalReason, run.CancellationRequestedAt }).FirstOrDefault()
            }).ToListAsync(cancellationToken);
        var selectedJob = rows.FirstOrDefault()?.Job;
        var chain = selectedJob is null || !CurrentChainQuery.AppliesTo(selectedJob) ? null : await context.BackupChains.AsNoTracking()
            .Where(CurrentChainQuery.Matches(tenantId, selectedJob.Id, selectedJob.Configuration.Database))
            .OrderByDescending(CurrentChainQuery.IsActive).ThenByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
            .Select(item => new BackupChainView(item.Id, item.AdmissionState.ToString(), item.AnchorArtifactId, item.DatabaseName, item.DatabaseFamilyId,
                item.CreatedAt, item.ClosedAt, item.LastMemberAt, item.BrokenReason))
            .FirstOrDefaultAsync(cancellationToken);
        RestorePointWindowView? window = null;
        var onlyByDownload = false;
        var olderBackupsKept = false;
        if (jobId is not null)
        {
            var members = await RestorePointMemberQuery.LoadAsync(context, tenantId, jobId.Value, now, cancellationToken);
            var resolution = RestorePointResolver.Resolve(members, null, now);
            var retention = rows.FirstOrDefault()?.Job.RetentionPolicy is { Enabled: true } policy ? policy : null;
            window = RestorePointWindow.From(resolution.Paths, retention is null ? null : (retention.KeepFor, now));
            olderBackupsKept = window?.ExceedsKeepFor == true
                || retention is not null && await HasKeptBackupBeforeAsync(context, tenantId, jobId.Value, now - retention.KeepFor, cancellationToken);
            onlyByDownload = members.Count > 0 ? resolution.RestoreOnlyByDownload
                : await RestorePointMemberQuery.OnlyByDownloadWithoutChainAsync(context, tenantId, jobId.Value, now, cancellationToken);
        }
        return rows.Select(row =>
        {
            var view = BackupOrchestrator.ToView(row.Job, now);
            var last = row.LastRun;
            return view with { Version = row.Version, AgentName = row.AgentName, AgentRevoked = row.AgentRevoked, Chain = chain, RestorableWindow = window, RestoreOnlyByDownload = onlyByDownload, OlderBackupsKept = olderBackupsKept, LastRun = last is null ? null : new(last.Id, BackupOrchestrator.RunStatus(last.Status, last.CancellationRequestedAt), last.CreatedAt, last.StartedAt, last.CompletedAt, last.TerminalReason) };
        }).ToArray();
    }

    private static Task<bool> HasKeptBackupBeforeAsync(PlatformDbContext context, TenantId tenantId, Guid jobId, DateTimeOffset periodStart,
        CancellationToken cancellationToken) =>
        (from artifact in context.BackupArtifacts.AsNoTracking()
         join attempt in context.BackupRunAttempts.AsNoTracking() on new { artifact.AttemptId, artifact.TenantId } equals new { AttemptId = attempt.Id, attempt.TenantId }
         join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
         where artifact.TenantId == tenantId && run.JobId == jobId
             && (artifact.BackupFinishedAt ?? artifact.AcceptedAt) < periodStart
             && artifact.Replicas.Any(replica => replica.Status != BackupReplicaStatus.Deleted)
             && (artifact.RetentionPinnedAt != null
                 || run.Status == BackupStatus.Succeeded && run.SkippedFiles == null
                 && context.BackupRuns.Any(newer => newer.TenantId == tenantId && newer.JobId == jobId
                     && newer.Status == BackupStatus.Succeeded && newer.SkippedFiles != null && newer.CreatedAt > run.CreatedAt)
                 && !context.BackupRuns.Any(newer => newer.TenantId == tenantId && newer.JobId == jobId
                     && newer.Status == BackupStatus.Succeeded && newer.SkippedFiles == null && newer.CreatedAt > run.CreatedAt))
         select artifact.Id).AnyAsync(cancellationToken);

    private static async Task<IReadOnlyList<BackupRunView>> RunViewsAsync(PlatformDbContext context, TenantId tenantId, IReadOnlyList<BackupRun> runs, CancellationToken cancellationToken)
    {
        if (runs.Count == 0) return [];
        var jobIds = runs.Select(run => run.JobId).Distinct().ToArray();
        var agentIds = runs.Select(run => run.AgentId).Distinct().ToArray();
        var jobs = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && jobIds.Contains(job.Id)).ToDictionaryAsync(job => job.Id, job => new { job.Name, job.RetentionPolicy }, cancellationToken);
        var agents = await context.Agents.AsNoTracking().Where(agent => agent.TenantId == tenantId && agentIds.Contains(agent.Id)).ToDictionaryAsync(agent => agent.Id, agent => agent.HostName, cancellationToken);
        return runs.Select(run => BackupOrchestrator.ToView(run, jobs.GetValueOrDefault(run.JobId)?.RetentionPolicy) with { JobName = jobs.GetValueOrDefault(run.JobId)?.Name, AgentName = agents.GetValueOrDefault(run.AgentId) }).ToArray();
    }
}
