using System.Globalization;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Quota;
using BackupPlatform.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Infrastructure.Notifications;

public sealed class PostgreSqlNotificationObservationSource(
    DbContextOptions<PlatformDbContext> options, IStorageUsageService usage, AgentConnectivityOptions connectivity, ILogger<PostgreSqlNotificationObservationSource> logger)
    : INotificationObservationSource
{
    private const int MaximumFailuresPerSweep = 200;
    private static readonly TimeSpan FailureLookback = TimeSpan.FromDays(7);

    public async Task<IReadOnlyList<ObservationSet>> CollectAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sets = new List<ObservationSet>();
        foreach (var type in NotificationEventTypes.Selectable)
        {
            try
            {
                sets.Add(type switch
                {
                    NotificationEventTypes.BackupFailed => new(type, false, await FailedRunsAsync(policy, now, cancellationToken)),
                    NotificationEventTypes.BackupStale => new(type, true, await StaleJobsAsync(policy, now, cancellationToken)),
                    NotificationEventTypes.AgentOffline => new(type, true, await OfflineAgentsAsync(policy, now, cancellationToken)),
                    NotificationEventTypes.QuotaCritical => new(type, true, await QuotaAsync(policy, now, cancellationToken)),
                    NotificationEventTypes.ReplicaDegraded => new(type, true, await DegradedReplicasAsync(policy, cancellationToken)),
                    NotificationEventTypes.StorageCapacityCritical => new(type, true, await StorageCapacityAsync(policy, now, cancellationToken)),
                    NotificationEventTypes.BackupSizeSmall => new(type, false, await SmallBackupsAsync(policy, now, cancellationToken)),
                    _ => throw new InvalidOperationException("Unknown notification event type.")
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError("Notification detector {EventType} for tenant {TenantId} failed ({ExceptionType}); its conditions are left untouched.", type, policy.TenantId, exception.GetType().Name);
            }
        }
        return sets;
    }

    public async Task<IReadOnlySet<Guid>> RetiredSubjectsAsync(TenantId tenantId, string type, IReadOnlyCollection<Guid> subjectIds, CancellationToken cancellationToken)
    {
        if (subjectIds.Count == 0) return new HashSet<Guid>();
        await using var context = PlatformOperationsDbContext.Create(options);
        HashSet<Guid> inService;
        switch (type)
        {
            case NotificationEventTypes.AgentOffline:
                var agentIds = subjectIds.Select(id => new AgentId(id)).ToList();
                inService = (await context.Agents.AsNoTracking().Where(agent => agent.TenantId == tenantId && agentIds.Contains(agent.Id) && agent.Status == AgentStatus.Active)
                    .Select(agent => agent.Id).ToListAsync(cancellationToken)).Select(id => id.Value).ToHashSet();
                break;
            case NotificationEventTypes.BackupStale:
                var jobs = await context.BackupJobs.AsNoTracking().Include(job => job.Plan)
                    .Where(job => job.TenantId == tenantId && subjectIds.Contains(job.Id) && job.Enabled).ToListAsync(cancellationToken);
                var scheduled = jobs.Where(job => job.FullEntry.Schedule.Enabled).ToList();
                var jobIds = scheduled.Select(job => job.Id).ToList();
                var lastSuccess = await context.BackupRuns.AsNoTracking().Where(run => run.TenantId == tenantId && run.Status == BackupStatus.Succeeded && jobIds.Contains(run.JobId))
                    .GroupBy(run => run.JobId).Select(group => new { JobId = group.Key, At = group.Max(run => run.CompletedAt) })
                    .ToDictionaryAsync(row => row.JobId, row => row.At, cancellationToken);
                inService = scheduled.Where(job => lastSuccess.TryGetValue(job.Id, out var last) && last >= job.FullEntry.Schedule.EffectiveFrom)
                    .Select(job => job.Id).ToHashSet();
                break;
            case NotificationEventTypes.ReplicaDegraded:
                inService = (await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && subjectIds.Contains(job.Id) && job.Enabled)
                    .Select(job => job.Id).ToListAsync(cancellationToken)).ToHashSet();
                break;
            case NotificationEventTypes.StorageCapacityCritical:
                inService = (await context.StorageConnections.AsNoTracking().Where(conn => conn.TenantId == tenantId && subjectIds.Contains(conn.Id) && conn.Enabled)
                    .Select(conn => conn.Id).ToListAsync(cancellationToken)).ToHashSet();
                break;
            default:
                return new HashSet<Guid>();
        }
        return subjectIds.Where(id => !inService.Contains(id)).ToHashSet();
    }

    private async Task<IReadOnlyList<NotificationObservation>> FailedRunsAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var since = new[] { policy.ActiveSince ?? policy.UpdatedAt, now - FailureLookback }.Max();
        var failures = await context.BackupRuns.AsNoTracking()
            .Where(run => run.TenantId == policy.TenantId && (run.Status == BackupStatus.Failed || run.Status == BackupStatus.AgentLost) && run.CompletedAt >= since)
            .OrderByDescending(run => run.CompletedAt).Take(MaximumFailuresPerSweep)
            .Select(run => new { run.Id, run.JobId, run.Status, run.TerminalReason, run.CompletedAt }).ToListAsync(cancellationToken);
        var jobNames = await JobNamesAsync(context, policy, failures.Select(run => run.JobId).Distinct().ToList(), cancellationToken);
        var jobAgents = await JobAgentsAsync(context, policy.TenantId, failures.Select(run => run.JobId).Distinct().ToList(), cancellationToken);
        return failures.Select(run => new NotificationObservation(
            $"{NotificationEventTypes.BackupFailed}:{run.Id:N}", NotificationEventTypes.BackupFailed, NotificationSeverity.Critical,
            new("backup_job", run.JobId, jobNames.GetValueOrDefault(run.JobId, "Backup job")), run.CompletedAt!.Value,
            WithAgent(new Dictionary<string, string> { ["code"] = Code(run.TerminalReason, run.Status == BackupStatus.AgentLost ? "agent_lost" : "failed"), ["runId"] = run.Id.ToString("D") }, run.JobId, jobAgents))).ToList();
    }

    private async Task<IReadOnlyList<NotificationObservation>> SmallBackupsAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var since = new[] { policy.ActiveSince ?? policy.UpdatedAt, now - FailureLookback }.Max();
        var rows = await context.Database.SqlQuery<SmallBackupRow>($"""
            WITH full_runs AS (
                SELECT run."Id" AS "RunId", run."JobId", run."CompletedAt",
                    COALESCE((SELECT SUM(artifact."SizeBytes")
                        FROM backup_artifacts artifact
                        JOIN backup_run_attempts attempt ON attempt."Id" = artifact."AttemptId" AND attempt."TenantId" = run."TenantId"
                        WHERE attempt."RunId" = run."Id" AND attempt."TenantId" = run."TenantId"
                          AND attempt."Status" = 4 AND attempt."Number" = run."CurrentAttemptNumber"), 0) AS "SizeBytes"
                FROM backup_runs run
                WHERE run."TenantId" = {policy.TenantId.Value} AND run."BackupType" = 'Full' AND run."Status" = 4 AND run."CompletedAt" IS NOT NULL
            ), ordered AS (
                SELECT "RunId", "JobId", "CompletedAt", "SizeBytes",
                    LAG("SizeBytes") OVER (PARTITION BY "JobId" ORDER BY "CompletedAt", "RunId") AS "PreviousSizeBytes"
                FROM full_runs
            )
            SELECT ordered."RunId", ordered."JobId", ordered."CompletedAt", ordered."SizeBytes", ordered."PreviousSizeBytes"
            FROM ordered
            WHERE ordered."CompletedAt" >= {since} AND ordered."PreviousSizeBytes" IS NOT NULL AND ordered."SizeBytes" < ordered."PreviousSizeBytes" / 2
              AND NOT EXISTS (SELECT 1 FROM notification_events event
                  WHERE event."TenantId" = {policy.TenantId.Value}
                    AND event."DedupKey" = {NotificationEventTypes.BackupSizeSmall + ":"} || replace(ordered."RunId"::text, '-', ''))
            ORDER BY ordered."CompletedAt", ordered."RunId"
            LIMIT {MaximumFailuresPerSweep}
            """).ToListAsync(cancellationToken);
        var names = await JobNamesAsync(context, policy, rows.Select(row => row.JobId).Distinct().ToList(), cancellationToken);
        var agents = await JobAgentsAsync(context, policy.TenantId, rows.Select(row => row.JobId).Distinct().ToList(), cancellationToken);
        return rows.Select(row => new NotificationObservation(
            $"{NotificationEventTypes.BackupSizeSmall}:{row.RunId:N}", NotificationEventTypes.BackupSizeSmall, NotificationSeverity.Warning,
            new("backup_job", row.JobId, names.GetValueOrDefault(row.JobId, "Backup job")), row.CompletedAt,
            WithAgent(new Dictionary<string, string>
            {
                ["runId"] = row.RunId.ToString("D"),
                ["sizeBytes"] = row.SizeBytes.ToString(CultureInfo.InvariantCulture),
                ["previousSizeBytes"] = row.PreviousSizeBytes.ToString(CultureInfo.InvariantCulture)
            }, row.JobId, agents))).ToList();
    }

    private sealed class SmallBackupRow
    {
        public Guid RunId { get; set; }
        public Guid JobId { get; set; }
        public DateTimeOffset CompletedAt { get; set; }
        public long SizeBytes { get; set; }
        public long PreviousSizeBytes { get; set; }
    }

    private async Task<IReadOnlyList<NotificationObservation>> StaleJobsAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var jobs = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == policy.TenantId && job.Enabled).ToListAsync(cancellationToken);
        var lastSuccess = await context.BackupRuns.AsNoTracking().Where(run => run.TenantId == policy.TenantId && run.Status == BackupStatus.Succeeded && run.CompletedAt <= now)
            .GroupBy(run => run.JobId).Select(group => new { JobId = group.Key, At = group.Max(run => run.CompletedAt) }).ToDictionaryAsync(row => row.JobId, row => row.At, cancellationToken);
        var jobAgents = await JobAgentsAsync(context, policy.TenantId, jobs.Select(job => job.Id).ToList(), cancellationToken);
        var stale = new List<NotificationObservation>();
        foreach (var job in jobs)
        {
            var last = lastSuccess.GetValueOrDefault(job.Id);
            if (BackupHealthEvaluator.StaleSince(job, last, now) is not { } since) continue;
            var reference = last ?? job.CreatedAt;
            stale.Add(new($"{NotificationEventTypes.BackupStale}:{job.Id:N}", NotificationEventTypes.BackupStale, NotificationSeverity.Warning,
                new("backup_job", job.Id, job.Name), since, WithAgent(new Dictionary<string, string> { ["hours"] = ((long)(now - reference).TotalHours).ToString() }, job.Id, jobAgents)));
        }
        return stale;
    }

    private async Task<IReadOnlyList<NotificationObservation>> OfflineAgentsAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var threshold = TimeSpan.FromMinutes(NotificationPolicy.DefaultAgentOfflineAfterMinutes) is var configured && configured > connectivity.OfflineTimeout ? configured : connectivity.OfflineTimeout;
        var cutoff = now - threshold;
        var seen = await context.AgentConnectivity.AsNoTracking().Where(record => record.TenantId == policy.TenantId && record.LastSeenAt < cutoff)
            .Select(record => new { record.AgentId, record.LastSeenAt }).ToListAsync(cancellationToken);
        if (seen.Count == 0) return [];
        var agents = await context.Agents.AsNoTracking().Where(agent => agent.TenantId == policy.TenantId && agent.Status == AgentStatus.Active)
            .Select(agent => new { agent.Id, agent.HostName }).ToListAsync(cancellationToken);
        var names = agents.ToDictionary(agent => agent.Id.Value, agent => agent.HostName);
        return seen.Where(record => names.ContainsKey(record.AgentId.Value)).Select(record => new NotificationObservation(
            $"{NotificationEventTypes.AgentOffline}:{record.AgentId.Value:N}", NotificationEventTypes.AgentOffline, NotificationSeverity.Critical,
            new("agent", record.AgentId.Value, names[record.AgentId.Value] is { Length: > 0 } host ? host : "Agent " + record.AgentId.Value.ToString("N")[..8]),
            record.LastSeenAt + threshold, new Dictionary<string, string> { ["minutes"] = ((long)(now - record.LastSeenAt).TotalMinutes).ToString() })).ToList();
    }

    private async Task<IReadOnlyList<NotificationObservation>> QuotaAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await usage.GetQuotaStatusAsync(policy.TenantId, now, cancellationToken) is not { LimitBytes: > 0 } status) return [];
        var committed = QuotaStateResolver.Committed(status.UsedBytes, status.ReservedBytes);
        var percent = ((long)Math.Min(999, (decimal)committed * 100 / status.LimitBytes.Value)).ToString(CultureInfo.InvariantCulture);
        NotificationObservation At(string level, NotificationSeverity severity) => new($"{NotificationEventTypes.QuotaCritical}:{policy.TenantId.Value:N}:{level}",
            NotificationEventTypes.QuotaCritical, severity, new("quota", policy.TenantId.Value, "Storage quota"), now, new Dictionary<string, string> { ["percent"] = percent, ["state"] = level });
        return status.State switch
        {
            QuotaState.Warning => [At("warning", NotificationSeverity.Warning)],
            QuotaState.Critical => [At("warning", NotificationSeverity.Warning), At("critical", NotificationSeverity.Critical)],
            QuotaState.OverQuota => [At("warning", NotificationSeverity.Warning), At("critical", NotificationSeverity.Critical), At("exceeded", NotificationSeverity.Critical)],
            _ => []
        };
    }

    private async Task<IReadOnlyList<NotificationObservation>> DegradedReplicasAsync(NotificationPolicy policy, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var jobs = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == policy.TenantId && job.Enabled).Select(job => new { job.Id, job.Name }).ToListAsync(cancellationToken);
        if (jobs.Count == 0) return [];
        var jobIds = jobs.Select(job => job.Id).ToList();
        var latest = await context.BackupRuns.AsNoTracking().Where(run => run.TenantId == policy.TenantId && run.Status == BackupStatus.Succeeded && jobIds.Contains(run.JobId))
            .GroupBy(run => run.JobId).Select(group => group.OrderByDescending(run => run.CompletedAt).ThenByDescending(run => run.Id).Select(run => run.Id).First()).ToListAsync(cancellationToken);
        var runs = await BackupRunQueries.Runs(context).AsNoTracking().Where(run => run.TenantId == policy.TenantId && latest.Contains(run.Id)).ToListAsync(cancellationToken);
        var names = jobs.ToDictionary(job => job.Id, job => job.Name);
        var jobAgents = await JobAgentsAsync(context, policy.TenantId, jobIds, cancellationToken);
        var result = new List<NotificationObservation>();
        foreach (var run in runs)
        {
            var health = run.Attempts.Where(attempt => attempt.Status == BackupStatus.Succeeded).OrderByDescending(attempt => attempt.Number)
                .Select(attempt => BackupReplicationEvaluator.ForAttempt(run.Configuration, attempt)).FirstOrDefault(candidate => candidate is not null);
            if (health is null || health.Status == BackupReplicationStatuses.Healthy) continue;
            var severity = health.Status == BackupReplicationStatuses.Degraded ? NotificationSeverity.Warning : NotificationSeverity.Critical;
            result.Add(new($"{NotificationEventTypes.ReplicaDegraded}:{run.JobId:N}", NotificationEventTypes.ReplicaDegraded, severity, new("backup_job", run.JobId, names.GetValueOrDefault(run.JobId, "Backup job")),
                run.CompletedAt ?? run.CreatedAt, WithAgent(new Dictionary<string, string>
                {
                    ["status"] = health.Status == BackupReplicationStatuses.Degraded ? "degraded" : "insufficient",
                    ["verified"] = health.VerifiedReplicas.ToString(), ["required"] = health.RequiredVerifiedReplicas.ToString(), ["runId"] = run.Id.ToString("D")
                }, run.JobId, jobAgents)));
        }
        return result;
    }

    private async Task<IReadOnlyList<NotificationObservation>> StorageCapacityAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await CollectStorageCapacityAsync(context, policy.TenantId, cancellationToken);
    }

    internal static async Task<IReadOnlyList<NotificationObservation>> CollectStorageCapacityAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken)
    {
        var connections = await context.StorageConnections.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.Enabled && !c.AdministrativelyDisabled && c.ProviderType != Domain.Storage.StorageProviderTypes.Central)
            .Select(c => new { c.Id, c.Name })
            .ToListAsync(cancellationToken);
        if (connections.Count == 0) return [];

        var names = connections.ToDictionary(c => c.Id, c => c.Name);
        var observations = new List<NotificationObservation>();
        foreach (var conn in connections)
        {
            var snapshot = await context.StorageCapacitySnapshots.AsNoTracking()
                .Where(s => s.TenantId == tenantId && s.ConnectionId == conn.Id && s.Status != Domain.Storage.StorageCapacityStatus.CapacityUnavailable)
                .OrderByDescending(s => s.ReportedAt)
                .ThenByDescending(s => s.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (snapshot is null) continue;

            var evaluated = Domain.Storage.StorageCapacityStatus.Evaluate(snapshot.TotalBytes, snapshot.UsedBytes, snapshot.FreeBytes);
            if (evaluated != Domain.Storage.StorageCapacityStatus.Critical) continue;
            var percent = snapshot.TotalBytes > 0 && snapshot.UsedBytes.HasValue
                ? (long)Math.Min(999, (double)snapshot.UsedBytes.Value * 100 / snapshot.TotalBytes.Value)
                : 90;
            observations.Add(new(
                $"{NotificationEventTypes.StorageCapacityCritical}:{snapshot.ConnectionId:N}",
                NotificationEventTypes.StorageCapacityCritical,
                NotificationSeverity.Critical,
                new("storage_connection", snapshot.ConnectionId, names.GetValueOrDefault(snapshot.ConnectionId, "Storage connection")),
                snapshot.ReportedAt,
                new Dictionary<string, string>
                {
                    ["percent"] = percent.ToString(),
                    ["totalBytes"] = snapshot.TotalBytes?.ToString() ?? "",
                    ["usedBytes"] = snapshot.UsedBytes?.ToString() ?? "",
                    ["freeBytes"] = snapshot.FreeBytes?.ToString() ?? ""
                }));
        }
        return observations;
    }

    private static async Task<Dictionary<Guid, (Guid AgentId, string? AgentName)>> JobAgentsAsync(PlatformDbContext context, TenantId tenantId, IReadOnlyCollection<Guid> jobIds, CancellationToken cancellationToken)
    {
        if (jobIds.Count == 0) return [];
        var jobs = await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && jobIds.Contains(job.Id))
            .Select(job => new { job.Id, job.AgentId }).ToListAsync(cancellationToken);
        var agentIds = jobs.Select(job => job.AgentId).Distinct().ToList();
        var agents = await context.Agents.AsNoTracking().Where(agent => agentIds.Contains(agent.Id))
            .Select(agent => new { agent.Id, agent.HostName }).ToListAsync(cancellationToken);
        var names = agents.ToDictionary(agent => agent.Id.Value, agent => agent.HostName);
        return jobs.ToDictionary(job => job.Id, job => (job.AgentId.Value, names.GetValueOrDefault(job.AgentId.Value)));
    }

    private static Dictionary<string, string> WithAgent(Dictionary<string, string> facts, Guid jobId, Dictionary<Guid, (Guid AgentId, string? AgentName)> agents)
    {
        if (agents.TryGetValue(jobId, out var agent))
        {
            facts["agentId"] = agent.AgentId.ToString("D");
            if (!string.IsNullOrWhiteSpace(agent.AgentName)) facts["agentName"] = agent.AgentName.Length > 100 ? agent.AgentName[..100] : agent.AgentName;
        }
        return facts;
    }

    private static async Task<Dictionary<Guid, string>> JobNamesAsync(PlatformDbContext context, NotificationPolicy policy, List<Guid> jobIds, CancellationToken cancellationToken) =>
        jobIds.Count == 0 ? [] : await context.BackupJobs.AsNoTracking().Where(job => job.TenantId == policy.TenantId && jobIds.Contains(job.Id)).ToDictionaryAsync(job => job.Id, job => job.Name, cancellationToken);

    private static string Code(string? value, string fallback) =>
        value is { Length: > 0 and <= 64 } && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.') ? value : fallback;
}
