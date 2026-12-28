using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Storage;

public static class StorageConnectionAuditActions
{
    public const string Created = "storage_connection.created";
    public const string Updated = "storage_connection.updated";
    public const string Enabled = "storage_connection.enabled";
    public const string Disabled = "storage_connection.disabled";
    public const string Deleted = "storage_connection.deleted";
    public const string Tested = "storage_connection.tested";
    public const string SecretRotated = "storage_connection.secret_rotated";
    public const string SecretCleared = "storage_connection.secret_cleared";
    public const string QuotaScopeChanged = "storage_connection.quota_scope_changed";
    public const string SftpFolderCreated = "storage_connection.sftp_folder_created";

    public const string TargetType = "storage_connection";
}

public sealed class InvalidStorageConnectionException(string field, string code)
    : Exception($"Invalid storage connection field '{field}' ({code}).")
{
    public string Field { get; } = field;
    public string Code { get; } = code;
}

public sealed record StorageScope(TenantId? TenantId, bool CanManage, AuditActorKind? TenantActorKind = null)
{
    public bool IsPlatform => TenantId is null;

    public static StorageScope Tenant(TenantId tenantId, bool canManage, AuditActorKind actorKind = AuditActorKind.UserAdmin) =>
        new(tenantId, canManage, actorKind);

    public static StorageScope Platform { get; } = new(null, true, AuditActorKind.PlatformAdmin);

    public static StorageScope Automated { get; } = new(TenantId: null, CanManage: true, TenantActorKind: AuditActorKind.System);

    public AuditActorKind ActorKind => TenantActorKind ?? (IsPlatform ? AuditActorKind.PlatformAdmin : AuditActorKind.UserAdmin);
}

public sealed record StorageActor(UserId UserId, AuditActorKind Kind);

public sealed record StorageConnectionRecord(StorageConnection Connection, string? TenantName, int ReplicaCount, long StoredBytes);

public sealed record StorageConnectionPermissions(bool CanEdit, bool CanSetQuotaScope, bool CanToggle, bool CanDelete, bool CanManageSecret, bool CanTest);

public sealed record StorageTestSummary(StorageTestStatus Status, string? Code, string Message, DateTimeOffset TestedAt);

public sealed record StorageConnectionView(
    Guid Id, Guid TenantId, string? TenantName, string Name, string ProviderType, string ProviderDisplayName, StorageProviderAvailability Availability,
    StorageOwnership Ownership, string QuotaScope, bool Enabled, bool IsDefault, IReadOnlyList<string> Capabilities,
    IReadOnlyDictionary<string, string> Configuration, bool HasSecret, IReadOnlyList<string> SecretFieldNames, DateTimeOffset? SecretUpdatedAt,
    StorageTestSummary? LastTest, int ReplicaCount, long StoredBytes, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? StateChangedAt,
    StorageConnectionPermissions Permissions, bool AdministrativelyDisabled, bool EffectiveEnabled);

public sealed record StorageTestResult(StorageTestStatus Status, string? Code, string Message, string? ResolvedFolder = null);

public sealed record StorageTestOutcome(StorageConnectionView Connection, StorageTestSummary Test, double DurationMilliseconds);

public sealed record StorageConnectionFilter(StorageOwnership? Ownership, string? ProviderType, TenantId? TenantId, bool? Enabled, bool ExcludeSmb = false);

public enum StorageConnectionOutcome
{
    Changed = 1,
    Unchanged = 2,
    NotFound = 3,
    TenantNotFound = 4,
    NameTaken = 5,
    LimitReached = 6,
    InUse = 7,
    ConcurrentUpdate = 8,
    Rejected = 9
}

public sealed record StorageConnectionResult(StorageConnectionOutcome Outcome, StorageConnectionRecord? Record = null, string? Code = null);

public sealed record StorageAuditEntry(string Action, IReadOnlyDictionary<string, object?> Details);

public sealed record StorageMutationResult(
    bool Changed, IReadOnlyList<StorageAuditEntry>? Audit = null, bool AffectsQuota = false, string? RejectionCode = null)
{
    public static StorageMutationResult NoChange { get; } = new(false);

    public static StorageMutationResult Rejected(string code) => new(false, RejectionCode: code);
}

public delegate StorageMutationResult StorageMutation(StorageConnection connection, DateTimeOffset now);

public interface IStorageConnectionOperations
{
    Task<IReadOnlyList<StorageConnectionRecord>?> ListAsync(TenantId tenantId, CancellationToken cancellationToken);

    Task<StorageConnectionRecord?> FindAsync(Guid id, TenantId? tenantScope, CancellationToken cancellationToken);

    Task<StorageConnectionResult> CreateAsync(
        StorageConnection connection, int? maxPerTenant, StorageActor actor, IReadOnlyDictionary<string, object?> auditDetails, DateTimeOffset now, CancellationToken cancellationToken);

    Task<StorageConnectionResult> MutateAsync(
        Guid id, TenantId? tenantScope, StorageMutation mutation, StorageActor actor, DateTimeOffset now, CancellationToken cancellationToken);

    Task<StorageConnectionResult> DeleteAsync(Guid id, TenantId? tenantScope, StorageActor actor, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IStorageConnectionStore : IStorageConnectionOperations
{
    Task RecordSftpFolderCreatedAsync(Guid id, TenantId tenantId, StorageActor actor, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IStorageConnectionPlatformStore : IStorageConnectionOperations
{
    Task<PagedResult<StorageConnectionRecord>> SearchAsync(StorageConnectionFilter filter, ListQuery query, CancellationToken cancellationToken);
}
