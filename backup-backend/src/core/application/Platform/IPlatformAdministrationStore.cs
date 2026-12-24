using BackupPlatform.Application.Lists;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Application.Platform;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, long TotalCount, int Page, int PageSize);

public sealed record PlatformTenantItem(TenantId TenantId, string Name, int MemberCount, int AgentCount, bool EnrollmentEnabled, Guid? PlanId, string? PlanName);

public sealed record PlatformTenantFilter(Guid? PlanId = null, bool? Unassigned = null, bool? EnrollmentEnabled = null, bool? StoppedDeletions = null);
public sealed record PlatformTenantDetail(
    TenantId TenantId, string Name, int MemberCount, int EnabledBackupJobs, bool EnrollmentEnabled, DateTimeOffset? EnrollmentChangedAt);

public sealed record TenantDeletionReplica(Guid ReplicaId, string FileName, string Provider, string? StorageName, string State, bool CanRetry, string? FailureCode);
public sealed record TenantDeletionStatus(DateTimeOffset? RequestedAt, int Deleted, int Waiting, int Stopped, int Retryable, int Unverified);
public sealed record TenantDeletionRetry(int Retried);
public static class TenantDeletionReplicaStates
{
    public const string Stopped = "stopped";
    public const string Waiting = "waiting";
    public const string Unverified = "unverified";
}

public sealed record PlatformUserItem(
    UserId UserId, string DisplayName, string? Username, string? Email, UserRole Role, int MembershipCount,
    bool IsDisabled, bool IsManuallyDisabled, bool IsNoMembershipDisabled, string? ManualDisableReason, DateTimeOffset? DeletionRequestedAt = null);
public sealed record PlatformMembershipItem(UserId UserId, string DisplayName, string? LoginIdentifier);

public sealed record PlatformAuditItem(
    Guid Id, DateTimeOffset At, UserId ActorUserId, string? ActorDisplayName, AuditActorKind ActorKind, string Action,
    TenantId? TenantId, string? TenantName, string TargetType, string TargetId, string DetailsJson);

public sealed record PlatformCounts(long Tenants, long Users, long EnabledBackupJobs, long FailedRunsLast24Hours);
public sealed record StoppedDeletionCustomer(Guid TenantId, string Name, int Copies);
public sealed record StoppedDeletionCounts(int Copies, int Tenants, int Retryable, IReadOnlyList<StoppedDeletionCustomer> Customers);

public enum PlatformChangeOutcome
{
    Changed = 1,
    Unchanged = 2,
    TenantNotFound = 3,
    UserNotFound = 4,
    MembershipNotFound = 5,
    AlreadyMember = 6,
    LoginTaken = 7,
    PlatformAdminCannotBeMember = 8,
    UserAdminMembershipRequired = 9,
    LastPlatformAdmin = 10,
    TenantNameTaken = 11,
    ConfirmationMismatch = 12,
    DeletionNotReady = 13,
    MemberOfAnotherTenant = 14,
    StorageAreaUnavailable = 15,
    AreaDisabled = 16,
    ReplicaNotFound = 17,
    ReplicaNotRetryable = 18
}
public sealed record PlatformChange<T>(PlatformChangeOutcome Outcome, T? Value = default) where T : class;

public interface IPlatformAdministrationStore
{
    Task<PlatformCounts> GetCountsAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<long> CountFailedRunsAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<StoppedDeletionCounts> CountStoppedDeletionsAsync(CancellationToken cancellationToken);

    Task<PagedResult<PlatformTenantItem>> ListTenantsAsync(ListQuery query, PlatformTenantFilter filter, CancellationToken cancellationToken);
    Task<PlatformTenantDetail?> GetTenantAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformTenantItem>> CreateTenantAsync(string name, Guid storageAreaId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformTenantItem>> RenameTenantAsync(TenantId tenantId, string name, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChangeOutcome> RequestTenantDeletionAsync(TenantId tenantId, string? confirmation, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> IsTenantDeletingAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<bool> IsVerifiedTenantDeletingAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<TenantDeletionStatus?> GetTenantDeletionAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<PlatformChange<PagedResult<TenantDeletionReplica>>> ListTenantDeletionReplicasAsync(TenantId tenantId, ListQuery query, string? state, CancellationToken cancellationToken);
    Task<PlatformChange<TenantDeletionRetry>> RetryStoppedTenantDeletionAsync(TenantId tenantId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChangeOutcome> RetryTenantDeletionReplicaAsync(TenantId tenantId, Guid replicaId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChangeOutcome> ForceFinishTenantDeletionAsync(TenantId tenantId, string? confirmation, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<PagedResult<PlatformUserItem>> ListUsersAsync(ListQuery query, UserRole? role, bool? disabled, CancellationToken cancellationToken);
    Task<PagedResult<PlatformUserItem>> ListMembershipCandidatesAsync(ListQuery query, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformUserItem>> CreateUserAsync(
        UserId userId, string displayName, string username, string? email, string passwordHash, UserRole role, IReadOnlyList<TenantId> tenantIds, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformUserItem>> UpdateUserAsync(
        UserId userId, string displayName, string username, string? email, UserRole role, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformUserItem>> DisableUserAsync(
        UserId userId, string? reason, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformUserItem>> EnableUserAsync(
        UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformUserItem>> AssignTemporaryPasswordAsync(
        UserId targetUserId, string passwordHash, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PagedResult<PlatformMembershipItem>?> ListMembershipsAsync(TenantId tenantId, ListQuery query, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformMembershipItem>> AddMembershipAsync(
        TenantId tenantId, UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PlatformChange<PlatformMembershipItem>> RemoveMembershipAsync(
        TenantId tenantId, UserId userId, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<PagedResult<PlatformAuditItem>> ListAuditAsync(TenantId? tenantId, ListQuery query, CancellationToken cancellationToken);
}
