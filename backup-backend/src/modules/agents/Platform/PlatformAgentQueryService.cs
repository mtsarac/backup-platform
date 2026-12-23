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

public interface IPlatformAgentStore
{
    Task<PagedResult<PlatformAgentRow>> ListAsync(
        PlatformAgentFilter filter, ListQuery query, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken);

    Task<AgentConnectivitySummary> SummarizeAsync(TenantId? tenantId, DateTimeOffset now, TimeSpan offlineTimeout, CancellationToken cancellationToken);

    Task<int> CountSilentAsync(DateTimeOffset now, TimeSpan silentAfter, CancellationToken cancellationToken);

    Task<AgentCertificateSummary> SummarizeCertificatesAsync(DateTimeOffset now, TimeSpan warningWindow, CancellationToken cancellationToken);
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

    public Task<int> CountSilentAsync(TimeSpan silentAfter, CancellationToken cancellationToken) =>
        store.CountSilentAsync(timeProvider.GetUtcNow(), silentAfter, cancellationToken);

    public Task<AgentCertificateSummary> SummarizeCertificatesAsync(TimeSpan warningWindow, CancellationToken cancellationToken) =>
        store.SummarizeCertificatesAsync(timeProvider.GetUtcNow(), warningWindow, cancellationToken);
}
