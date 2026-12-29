using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Flags;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal sealed class BackupHealthStoreCore(Func<TenantId?, PlatformDbContext> open, AgentConnectivityOptions connectivity, FeatureFlags? flags = null)
{
    internal async Task<TenantId?> FindJobTenantAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var db = open(null);
        return await db.BackupJobs.AsNoTracking().Where(job => job.Id == jobId).Select(job => job.TenantId).SingleOrDefaultAsync(cancellationToken);
    }

    internal async Task<IReadOnlyList<BackupHealthEvidence>> ReadAsync(TenantId tenantId, Guid? jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = open(tenantId);
        var rows = await db.BackupJobs.AsNoTracking().Where(job => job.TenantId == tenantId && job.ArchivedAt == null && (jobId == null || job.Id == jobId)
                && (jobId != null || !db.Agents.Any(agent => agent.TenantId == tenantId && agent.Id == job.AgentId && agent.Status == AgentStatus.Revoked)))
            .OrderBy(job => job.Name).ThenBy(job => job.Id).Select(job => new
            {
                Job = job,
                LastSuccess = db.BackupRuns.Where(run => run.TenantId == tenantId && run.JobId == job.Id && run.Status == BackupStatus.Succeeded && run.CompletedAt <= now)
                    .OrderByDescending(run => run.CompletedAt).ThenByDescending(run => run.Id)
                    .Select(run => new { run.CompletedAt, AttemptId = run.Attempts.Where(attempt => attempt.Number == run.CurrentAttemptNumber).Select(attempt => attempt.Id).First() }).FirstOrDefault(),
                HasActiveRun = db.BackupRuns.Any(run => run.TenantId == tenantId && run.JobId == job.Id &&
                    run.Status != BackupStatus.Succeeded && run.Status != BackupStatus.Failed && run.Status != BackupStatus.Cancelled && run.Status != BackupStatus.AgentLost),
                LastVerification = (from restore in db.RestoreOperations
                    join artifact in db.BackupArtifacts on restore.ArtifactId equals artifact.Id
                    join attempt in db.BackupRunAttempts on artifact.AttemptId equals attempt.Id
                    join run in db.BackupRuns on attempt.RunId equals run.Id
                    where restore.TenantId == tenantId && artifact.TenantId == tenantId && attempt.TenantId == tenantId && run.TenantId == tenantId && run.JobId == job.Id &&
                        restore.Purpose == RestorePurpose.Verification && restore.CompletedAt != null && restore.CompletedAt <= now
                    orderby restore.CompletedAt descending, restore.Id descending
                    select new { restore.Status, restore.CompletedAt }).FirstOrDefault(),
                ChainState = CurrentChainQuery.AppliesTo(job)
                    ? db.BackupChains.AsNoTracking().Where(chain => chain.TenantId == tenantId && chain.JobId == job.Id
                        && chain.DatabaseName.ToLower() == job.Configuration.Database.ToLower())
                        .OrderByDescending(CurrentChainQuery.IsActive).ThenByDescending(chain => chain.CreatedAt).ThenByDescending(chain => chain.Id)
                        .Select(chain => (BackupChainAdmissionState?)chain.AdmissionState).FirstOrDefault()
                    : (BackupChainAdmissionState?)null
            }).ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];
        var attemptIds = rows.Where(row => row.LastSuccess is not null).Select(row => row.LastSuccess!.AttemptId).ToArray();
        var copies = await (from artifact in db.BackupArtifacts
            join replica in db.BackupReplicas on artifact.Id equals replica.ArtifactId
            where artifact.TenantId == tenantId && replica.TenantId == tenantId && attemptIds.Contains(artifact.AttemptId)
            select new { artifact.AttemptId, Replica = replica }).AsNoTracking().ToListAsync(cancellationToken);
        var verifiedByAttempt = copies.Where(copy => copy.Replica.IsRestorable(now)).GroupBy(copy => copy.AttemptId)
            .ToDictionary(group => group.Key, group => group.Select(copy => copy.Replica.StorageConnectionId).Distinct().Count());
        var connections = await db.StorageConnections.AsNoTracking().Where(connection => connection.TenantId == tenantId)
            .Select(connection => new { connection.Id, connection.ProviderType, connection.IsDefault }).ToListAsync(cancellationToken);
        var snapshots = await LatestSnapshotsAsync(db, tenantId, now, cancellationToken);
        return rows.Select(row =>
        {
            var verified = row.LastSuccess is null ? 0 : verifiedByAttempt.GetValueOrDefault(row.LastSuccess.AttemptId);
            var capacity = row.Job.Configuration.Destinations.Where(destination => destination.StorageProvider != StorageProviderTypes.Central).Select(destination =>
            {
                var connectionId = destination.StorageConnectionId ?? connections.FirstOrDefault(connection => connection.IsDefault && connection.ProviderType == destination.StorageProvider)?.Id;
                return connectionId is { } id ? snapshots.GetValueOrDefault(id) : null;
            }).ToArray();
            return new BackupHealthEvidence(row.Job, row.LastSuccess?.CompletedAt, row.HasActiveRun, verified, row.LastVerification?.Status, row.LastVerification?.CompletedAt, capacity,
                row.ChainState);
        }).ToArray();
    }

    internal async Task<IReadOnlyList<BackupCapacityRisk>> ReadCapacityRisksAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = open(tenantId);
        var snapshots = await LatestSnapshotsAsync(db, tenantId, now, cancellationToken);
        var connections = await db.StorageConnections.AsNoTracking().Where(connection => connection.TenantId == tenantId && connection.ProviderType != StorageProviderTypes.Central)
            .Select(connection => new { connection.Id, connection.Name }).ToListAsync(cancellationToken);
        return connections.Where(connection => snapshots.TryGetValue(connection.Id, out var snapshot) && BackupHealthEvaluator.HasKnownCapacity(snapshot, now))
            .Select(connection =>
            {
                var snapshot = snapshots[connection.Id];
                return new BackupCapacityRisk(connection.Id, connection.Name, StorageCapacityStatus.Evaluate(snapshot.TotalBytes, snapshot.UsedBytes, snapshot.FreeBytes),
                    snapshot.TotalBytes, snapshot.UsedBytes, snapshot.FreeBytes, snapshot.ReportedAt);
            }).Where(risk => risk.Status is StorageCapacityStatus.Warning or StorageCapacityStatus.Critical)
            .OrderBy(risk => risk.Status == StorageCapacityStatus.Critical ? 0 : 1).ThenBy(risk => risk.ConnectionName).ThenBy(risk => risk.ConnectionId).ToArray();
    }

    internal async Task<(IReadOnlyList<BackupRecentSizeAnomaly> Items, int Total)> ReadRecentSizeAnomaliesAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!(flags?.IsEnabled(Features.SizeAnomaly) ?? true)) return ([], 0);
        await using var db = open(tenantId);
        var since = now.AddDays(-7);
        var warnings = from run in db.BackupRuns.AsNoTracking()
            join job in db.BackupJobs on run.JobId equals job.Id
            where run.TenantId == tenantId && job.TenantId == tenantId && job.ArchivedAt == null && run.Status == BackupStatus.Succeeded &&
                run.SizeAnomalyStatus == BackupSizeAnomalyStatuses.SizeAnomalyWarning && run.CompletedAt >= since && run.CompletedAt <= now
            select new { Run = run, JobName = job.Name };
        var total = await warnings.CountAsync(cancellationToken);
        var items = await warnings.OrderByDescending(row => row.Run.CompletedAt).ThenByDescending(row => row.Run.Id).Take(20)
            .Select(row => new BackupRecentSizeAnomaly(row.Run.Id, row.Run.JobId, row.JobName, row.Run.CompletedAt!.Value,
                row.Run.Attempts.Where(attempt => attempt.TenantId == tenantId && attempt.Number == row.Run.CurrentAttemptNumber)
                    .SelectMany(attempt => attempt.Artifacts).Where(artifact => artifact.TenantId == tenantId).Sum(artifact => artifact.SizeBytes),
                row.Run.SizeAnomalyBaselineBytes!.Value, row.Run.SizeAnomalyDeviationRatio!.Value))
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    private async Task<Dictionary<Guid, StorageCapacitySnapshot>> LatestSnapshotsAsync(PlatformDbContext db, TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var snapshots = (await db.StorageCapacitySnapshots.AsNoTracking().Where(snapshot => snapshot.TenantId == tenantId)
            .GroupBy(snapshot => snapshot.ConnectionId).Select(group => group.OrderByDescending(snapshot => snapshot.ReportedAt).ThenByDescending(snapshot => snapshot.Id).First())
            .ToListAsync(cancellationToken)).ToDictionary(snapshot => snapshot.ConnectionId);
        var ids = snapshots.Keys.ToArray();
        var connections = await db.StorageConnections.AsNoTracking().Where(connection => connection.TenantId == tenantId && ids.Contains(connection.Id)).ToListAsync(cancellationToken);
        foreach (var connection in connections)
            if (!await StorageCapacityAgentRouting.CanUseSnapshotAsync(db, connection, now, connectivity, cancellationToken)) snapshots.Remove(connection.Id);
        return snapshots;
    }
}
