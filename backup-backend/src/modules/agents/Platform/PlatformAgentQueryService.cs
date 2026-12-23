using BackupPlatform.Agents.Connectivity;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Agents;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Agents.Platform;

public sealed record PlatformAgentFilter(TenantId? TenantId, AgentConnectivityFilter Connectivity, AgentStatus? Status);

public sealed record PlatformAgentRow(
    string TenantName, AgentConnectivityListItem Item, int CapabilityCount, string? CapabilityRevision, DateTimeOffset? CapabilitiesReportedAt);

public sealed record PlatformAgentView(
    string TenantName, AgentStatusView Agent, int CapabilityCount, string? CapabilityRevision, DateTimeOffset? CapabilitiesReportedAt);

public sealed record AgentCertificateSummary(
    DateTimeOffset? NearestCertificateExpiry,
    int CertificatesExpiringSoon,
    int CertificatesExpired,
    int CertificatesUnknown,
    int CertificatesRevoked,
    DateTimeOffset? NearestCredentialExpiry,
    int CredentialsExpired,
    int CredentialsRevoked,
    int CredentialsMissing)
{
    public int CredentialsImpaired => CredentialsExpired + CredentialsRevoked + CredentialsMissing;
}

public sealed record AgentHealthSummary(int Silent, AgentCertificateSummary Certificates);

public interface IPlatformAgentStore
{
    Task<PagedResult<PlatformAgentRow>> ListAsync(
        PlatformAgentFilter filter, ListQuery query, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken);

    Task<AgentConnectivitySummary> SummarizeAsync(TenantId? tenantId, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken);

    Task<AgentHealthSummary> ReadHealthAsync(DateTimeOffset now, TimeSpan silentAfter, TimeSpan warningWindow, CancellationToken cancellationToken);
}

public sealed class PlatformAgentQueryService(
    IPlatformAgentStore store, AgentConnectivityQueryService connectivity, TimeProvider timeProvider, AgentConnectivityOptions options)
{
    public async Task<PagedResult<PlatformAgentView>> ListAsync(
        PlatformAgentFilter filter, ListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var now = timeProvider.GetUtcNow();
        var rows = await store.ListAsync(filter, query, now, options.OfflineTimeout, cancellationToken).ConfigureAwait(false);
        return new PagedResult<PlatformAgentView>(
            rows.Items.Select(row => new PlatformAgentView(
                row.TenantName, connectivity.ToView(row.Item, now, null), row.CapabilityCount, row.CapabilityRevision, row.CapabilitiesReportedAt)).ToList(),
            rows.TotalCount, rows.Page, rows.PageSize);
    }

    public Task<AgentConnectivitySummary> SummarizeAsync(TenantId? tenantId, CancellationToken cancellationToken) =>
        store.SummarizeAsync(tenantId, timeProvider.GetUtcNow(), options.OfflineTimeout, cancellationToken);

    public Task<AgentHealthSummary> ReadHealthAsync(TimeSpan silentAfter, TimeSpan warningWindow, CancellationToken cancellationToken) =>
        store.ReadHealthAsync(timeProvider.GetUtcNow(), silentAfter, warningWindow, cancellationToken);
}
