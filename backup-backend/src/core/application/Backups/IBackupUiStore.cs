using BackupPlatform.Domain.Backups;
using BackupPlatform.Application.Lists;
using BackupPlatform.Domain.Identity;

namespace BackupPlatform.Application.Backups;

public static class BackupJobHistoryResults
{
    public static readonly string[] Run = Enum.GetNames<BackupRunViewStatus>();
    public static readonly string[] Occurrence = Enum.GetNames<BackupOccurrenceOutcome>()
        .Where(name => name != nameof(BackupOccurrenceOutcome.RunCreated)).ToArray();
}
public sealed record BackupRunQuery(ListQuery List, Guid? JobId = null, Guid? AgentId = null, string? Status = null, DateTimeOffset? From = null, DateTimeOffset? To = null, string? Trigger = null);
public sealed record BackupRunPage(IReadOnlyList<BackupRunView> Items, long TotalCount, int Page, int PageSize);
public sealed record BackupJobHistoryQuery(ListQuery List, string? Type = null, string? Result = null);
public sealed record BackupJobHistoryItem(Guid Id, bool IsRun, DateTimeOffset At, string BackupType, string Result, string? ReasonCode, long? SizeBytes, Guid? RunId,
    BackupSkippedFilesView? SkippedFiles = null);
public sealed record BackupJobHistoryPage(IReadOnlyList<BackupJobHistoryItem> Items, long TotalCount, int Page, int PageSize);
public sealed record DashboardJobCounts(int Total, int Enabled, int Scheduled);
public sealed record DashboardRunCounts(int Active, int FailedLast24Hours, int SucceededLast24Hours, int Running, int RetryPending, int CancellationRequested, int StorageFailedLast24Hours, int ReplicationInsufficientLast24Hours = 0);
public sealed record DashboardArtifactCounts(int Total, long SizeBytes, int DeletePending, int DeleteFailed);
public sealed record BackupDashboardView(DashboardJobCounts Jobs, DashboardRunCounts Runs, DashboardArtifactCounts Artifacts, IReadOnlyList<BackupRunView> RecentRuns, IReadOnlyList<BackupJobView> UpcomingJobs);

public interface IBackupUiStore
{
    Task<IReadOnlyList<BackupJobView>> ListJobsAsync(TenantId tenantId, DateTimeOffset now, bool includeArchived, CancellationToken cancellationToken, bool? enabled = null);
    Task<BackupJobView?> GetJobAsync(TenantId tenantId, Guid jobId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupRunPage> ListRunsAsync(TenantId tenantId, BackupRunQuery query, CancellationToken cancellationToken);
    Task<BackupRunView?> GetRunAsync(TenantId tenantId, Guid runId, CancellationToken cancellationToken);
    Task<BackupDashboardView> GetDashboardAsync(TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<BackupJobHistoryPage> ListJobHistoryAsync(TenantId tenantId, Guid jobId, BackupJobHistoryQuery query, CancellationToken cancellationToken);
    Task<BackupHealthTimelineView> GetHealthTimelineAsync(TenantId tenantId, TimeZoneInfo zone, DateTimeOffset now, CancellationToken cancellationToken);
}
