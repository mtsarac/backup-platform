using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Contracts.Agents;
using BackupPlatform.Contracts.Storage;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Storage;

internal static class StorageCapacityAgentRouting
{
    public static async Task<bool> CanUseSnapshotAsync(PlatformDbContext db, StorageConnection connection, DateTimeOffset now,
        AgentConnectivityOptions connectivity, CancellationToken cancellationToken)
    {
        if (!connection.EffectiveEnabled) return false;
        if (connection.ProviderType is not (StorageProviderTypes.Local or StorageProviderTypes.Sftp)) return true;
        var agents = await ResolveAsync(db, connection, now, connectivity, cancellationToken);
        if (agents.Count == 0) return false;
        var pending = await db.StorageCapacityTasks.AsNoTracking()
            .Where(task => task.TenantId == connection.TenantId && task.ConnectionId == connection.Id && task.CompletedAt == null).ToListAsync(cancellationToken);
        return pending.Count == 0 || pending.Any(task => agents.Contains(task.AgentId) && task.ExpiresAt > now && (task.Attempts < 3 || task.LeaseExpiresAt > now));
    }

    public static Task<IReadOnlyList<Guid>> ResolveAsync(PlatformDbContext db, StorageConnection connection, DateTimeOffset now,
        AgentConnectivityOptions connectivity, CancellationToken cancellationToken) =>
        QueryAsync(db, connection, now, connectivity, requireOnline: true, agentId: null, cancellationToken);

    public static async Task<bool> IsEligibleAsync(PlatformDbContext db, StorageConnection connection, Guid agentId, DateTimeOffset now,
        AgentConnectivityOptions connectivity, CancellationToken cancellationToken) =>
        (await QueryAsync(db, connection, now, connectivity, requireOnline: false, agentId, cancellationToken)).Count == 1;

    private static async Task<IReadOnlyList<Guid>> QueryAsync(PlatformDbContext db, StorageConnection connection, DateTimeOffset now,
        AgentConnectivityOptions connectivity, bool requireOnline, Guid? agentId, CancellationToken cancellationToken)
    {
        if (!connection.EffectiveEnabled) return [];
        var local = connection.ProviderType == StorageProviderTypes.Local;
        Guid[] writers = local ? await WritersAsync(db, connection, cancellationToken) : [];
        var cutoff = now - connectivity.OfflineTimeout;
        var protocol = AgentProtocol.Current;
        var anyWriter = writers.Length == 0;
        var limit = agentId is not null ? 1 : local && anyWriter ? 2 : local ? writers.Length : 1;
        var agents = await db.Database.SqlQuery<Guid>($"""
            SELECT a."Id" AS "Value" FROM agents a
            JOIN agent_connectivity live ON live."AgentId" = a."Id" AND live."TenantId" = a."TenantId"
            JOIN agent_capabilities cap ON cap."AgentId" = a."Id" AND cap."TenantId" = a."TenantId"
            WHERE a."TenantId" = {connection.TenantId.Value} AND a."Status" = 2
              AND ({!requireOnline} OR live."LastSeenAt" >= {cutoff})
              AND ({agentId}::uuid IS NULL OR a."Id" = {agentId})
              AND cap."Identifier" = {CapacityProbeProtocol.Capability} AND cap."Support" = 1
              AND cap."Revision" = live."CapabilityRevision"
              AND ROW(live."ReportedProtocolMajor", live."ReportedProtocolMinor") = ROW({protocol.Major}, {protocol.Minor})
              AND ({anyWriter} OR a."Id" = ANY({writers}))
            ORDER BY a."Id" LIMIT {limit}
            """).ToListAsync(cancellationToken);
        return local && anyWriter && agents.Count != 1 ? [] : agents;
    }

    private static async Task<Guid[]> WritersAsync(PlatformDbContext db, StorageConnection connection, CancellationToken cancellationToken)
    {
        var jobs = await db.BackupJobs.AsNoTracking().Where(job => job.TenantId == connection.TenantId)
            .Select(job => new { job.AgentId, job.Configuration }).ToListAsync(cancellationToken);
        return [.. jobs.Where(job => job.Configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Local
                && (destination.StorageConnectionId == connection.Id || destination.StorageConnectionId is null && connection.IsDefault)))
            .Select(job => job.AgentId.Value).Distinct()];
    }
}
