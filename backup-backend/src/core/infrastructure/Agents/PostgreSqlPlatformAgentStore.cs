using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Agents.Credentials;
using BackupPlatform.Agents.Platform;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Lists;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Agents;

public sealed class PostgreSqlPlatformAgentStore(DbContextOptions<PlatformDbContext> options) : IPlatformAgentStore
{
    private sealed class AgentRow
    {
        public required Agent Agent { get; init; }
        public required string TenantName { get; init; }
        public AgentConnectivityRecord? Record { get; init; }
        public DateTimeOffset? EnrolledAt { get; init; }
        public required int ConnectivityRank { get; init; }
    }

    private static readonly SortMap<AgentRow> Sorts = SortMap<AgentRow>.Create()
        .Text("hostName", row => row.Agent.HostName)
        .Text("tenantName", row => row.TenantName)
        .Ordinal("status", row => row.Agent.Status, AgentStatus.Disabled, AgentStatus.Active, AgentStatus.Revoked, AgentStatus.PendingEnrollment)
        .Ordinal("connectivity", row => row.ConnectivityRank, 2, 1, 0)
        .Date("lastSeenAt", row => row.Record == null ? (DateTimeOffset?)null : row.Record.LastSeenAt)
        .Date("enrolledAt", row => row.EnrolledAt);

    public async Task<PagedResult<PlatformAgentRow>> ListAsync(
        PlatformAgentFilter filter, ListQuery listQuery, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var cutoff = (now - offlineTimeout).ToUniversalTime();
        var query = from agent in context.Agents.AsNoTracking()
                    join tenant in context.Tenants.AsNoTracking() on agent.TenantId equals tenant.Id
                    join record in context.AgentConnectivity.AsNoTracking() on agent.Id equals record.AgentId into joined
                    from record in joined.DefaultIfEmpty()
                    select new AgentRow
                    {
                        Agent = agent, TenantName = tenant.Name, Record = record,
                        EnrolledAt = context.AgentCredentials.Where(credential => credential.AgentId == agent.Id && credential.Generation == 1)
                            .Select(credential => (DateTimeOffset?)credential.IssuedAt).FirstOrDefault(),
                        ConnectivityRank = record == null ? 2 : record.LastSeenAt > cutoff ? 0 : 1
                    };
        if (filter.TenantId is { } tenantId)
        {
            query = query.Where(row => row.Agent.TenantId == tenantId);
        }
        if (filter.Status is { } status)
        {
            query = query.Where(row => row.Agent.Status == status);
        }
        query = filter.Connectivity switch
        {
            AgentConnectivityFilter.Online => query.Where(row => row.ConnectivityRank == 0),
            AgentConnectivityFilter.Offline => query.Where(row => row.ConnectivityRank == 1),
            AgentConnectivityFilter.Unknown => query.Where(row => row.ConnectivityRank == 2),
            _ => query
        };
        var page = await query
            .ApplySearch(listQuery, row => row.Agent.HostName, row => row.TenantName)
            .ApplySort(Sorts, listQuery, "enrolledAt", row => row.Agent.Id)
            .ToPagedResultAsync(listQuery, cancellationToken);
        var rows = page.Items;
        var ids = rows.Select(row => row.Agent.Id).ToArray();
        var capabilities = ids.Length == 0
            ? []
            : await context.AgentCapabilities.AsNoTracking().Where(capability => ids.Contains(capability.AgentId))
                .GroupBy(capability => capability.AgentId)
                .Select(group => new { AgentId = group.Key, Count = group.Count(), Revision = group.Max(capability => capability.Revision), ReportedAt = group.Max(capability => capability.ReportedAt) })
                .ToListAsync(cancellationToken);
        var capabilityByAgent = capabilities.ToDictionary(row => row.AgentId);
        var items = rows.Select(row =>
        {
            capabilityByAgent.TryGetValue(row.Agent.Id, out var capability);
            return new PlatformAgentRow(
                row.TenantName,
                new AgentConnectivityListItem(row.Agent, row.Record, row.EnrolledAt),
                capability?.Count ?? 0, capability?.Revision, capability?.ReportedAt);
        }).ToList();
        return new PagedResult<PlatformAgentRow>(items, page.TotalCount, page.Page, page.PageSize);
    }

    public async Task<AgentConnectivitySummary> SummarizeAsync(
        TenantId? tenantId, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var cutoff = (now - offlineTimeout).ToUniversalTime();
        var agents = context.Agents.AsNoTracking().AsQueryable();
        if (tenantId is not null)
        {
            agents = agents.Where(agent => agent.TenantId == tenantId);
        }
        var groups = await (from agent in agents
                            join record in context.AgentConnectivity.AsNoTracking() on agent.Id equals record.AgentId into joined
                            from record in joined.DefaultIfEmpty()
                            select new { agent.Status, Bucket = record == null ? 0 : record.LastSeenAt > cutoff ? 1 : 2 })
            .GroupBy(row => new { row.Status, row.Bucket })
            .Select(group => new { group.Key.Status, group.Key.Bucket, Count = group.Count() })
            .ToListAsync(cancellationToken);
        int Count(Func<AgentStatus, int, bool> predicate) => groups.Where(group => predicate(group.Status, group.Bucket)).Sum(group => group.Count);
        return new AgentConnectivitySummary(
            Online: Count((status, bucket) => status == AgentStatus.Active && bucket == 1),
            Offline: Count((status, bucket) => status == AgentStatus.Active && bucket == 2),
            Unknown: Count((status, bucket) => status is AgentStatus.Active or AgentStatus.PendingEnrollment && bucket == 0),
            Disabled: Count((status, _) => status == AgentStatus.Disabled),
            Revoked: Count((status, _) => status == AgentStatus.Revoked));
    }

    public async Task<int> CountSilentAsync(DateTimeOffset now, TimeSpan silentAfter, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var cutoff = (now - silentAfter).ToUniversalTime();
        return await (from agent in context.Agents.AsNoTracking()
                      join record in context.AgentConnectivity.AsNoTracking() on agent.Id equals record.AgentId
                      where agent.Status == AgentStatus.Active
                         && record.LastHeartbeatAt != null
                         && record.LastHeartbeatAt <= cutoff
                         && (agent.CertificateExpiresAt == null || agent.CertificateExpiresAt > now)
                         && context.AgentCredentials.Any(credential => credential.AgentId == agent.Id && credential.Status == AgentCredentialStatus.Active)
                      select agent.Id).CountAsync(cancellationToken);
    }

    public async Task<AgentCertificateSummary> SummarizeCertificatesAsync(DateTimeOffset now, TimeSpan warningWindow, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        var current = now.ToUniversalTime();
        var warningCutoff = current + warningWindow;
        var revoked = await context.Agents.AsNoTracking()
            .CountAsync(agent => agent.CertificateBound && agent.Status == AgentStatus.Revoked, cancellationToken);
        var certificates = await context.Agents.AsNoTracking()
            .Where(agent => agent.CertificateBound && agent.Status != AgentStatus.Revoked)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Nearest = group.Where(agent => agent.CertificateExpiresAt != null
                        && agent.CertificateRecordedAt != null
                        && agent.CertificateExpiresAt > agent.CertificateRecordedAt)
                    .Min(agent => agent.CertificateExpiresAt),
                ExpiringSoon = group.Count(agent => agent.CertificateExpiresAt != null
                    && agent.CertificateRecordedAt != null
                    && agent.CertificateExpiresAt > agent.CertificateRecordedAt
                    && agent.CertificateExpiresAt > current
                    && agent.CertificateExpiresAt <= warningCutoff),
                Expired = group.Count(agent => agent.CertificateExpiresAt != null
                    && agent.CertificateRecordedAt != null
                    && agent.CertificateExpiresAt > agent.CertificateRecordedAt
                    && agent.CertificateExpiresAt <= current),
                Unknown = group.Count(agent => agent.CertificateExpiresAt == null
                    || agent.CertificateRecordedAt == null
                    || agent.CertificateExpiresAt <= agent.CertificateRecordedAt)
            })
            .SingleOrDefaultAsync(cancellationToken);
        var credentials = await (from credential in context.AgentCredentials.AsNoTracking()
                                 join agent in context.Agents.AsNoTracking() on credential.AgentId equals agent.Id
                                 where agent.Status != AgentStatus.Revoked && credential.Status != AgentCredentialStatus.Revoked
                                 group credential by 1 into grouped
                                 select new
                                 {
                                     Nearest = grouped.Min(credential => credential.ExpiresAt),
                                     Expired = grouped.Count(credential => credential.ExpiresAt != null && credential.ExpiresAt <= current),
                                     Unknown = grouped.Count(credential => credential.ExpiresAt != null && credential.ExpiresAt <= credential.IssuedAt)
                                 })
            .SingleOrDefaultAsync(cancellationToken);
        return new AgentCertificateSummary(
            certificates?.Nearest,
            certificates?.ExpiringSoon ?? 0,
            certificates?.Expired ?? 0,
            certificates?.Unknown ?? 0,
            revoked,
            credentials?.Nearest,
            credentials?.Expired ?? 0,
            credentials?.Unknown ?? 0);
    }
}
