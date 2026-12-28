using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Backups;

public enum BackupReplicaStatus
{
    Available = 1,
    DeletePending,
    Deleting,
    DeleteFailed,
    Deleted,
    Quarantined
}

public enum BackupStorageExecutionLocation { Backend = 1, Agent = 2 }

public static class BackupReplicaStorage
{
    public static readonly IReadOnlyList<BackupReplicaStatus> OccupyingStatuses =
        [BackupReplicaStatus.Available, BackupReplicaStatus.DeletePending, BackupReplicaStatus.Deleting, BackupReplicaStatus.DeleteFailed, BackupReplicaStatus.Quarantined];

    public static bool Occupies(BackupReplicaStatus status) => status != BackupReplicaStatus.Deleted;
}

public sealed class BackupReplica : ITenantOwned
{
    private BackupReplica() { TenantId = null!; StorageProvider = null!; StorageTarget = null!; Key = null!; Checksum = null!; ChecksumAlgorithm = null!; VerificationState = null!; VerificationMethod = null!; }
    public BackupReplica(Guid id, TenantId tenantId, Guid artifactId, string storageProvider, string storageTarget,
        string key, long sizeBytes, string checksum, string checksumAlgorithm, string verificationState,
        string verificationMethod, DateTimeOffset createdAt, DateTimeOffset? verifiedAt,
        BackupStorageExecutionLocation? executionLocation = null, Guid? owningAgentId = null, Guid? storageConnectionId = null)
    {
        BackupGuard.Id(id);
        BackupGuard.Id(artifactId);
        ArgumentNullException.ThrowIfNull(tenantId);
        BackupGuard.Reference(storageProvider);
        BackupGuard.Text(storageTarget, 512);
        BackupGuard.RelativeKey(key);
        BackupGuard.Checksum(checksum, checksumAlgorithm);
        BackupGuard.Text(verificationMethod, 64);
        if (sizeBytes <= 0 || verificationState is not ("Verified" or "Unverified" or "Failed"))
            throw new ArgumentException("Invalid replica metadata.");
        if ((verificationState == "Verified") != verifiedAt.HasValue || verifiedAt < createdAt)
            throw new ArgumentException("Invalid replica verification timestamp.");
        var location = executionLocation ?? (storageProvider == StorageProviderTypes.Local ? BackupStorageExecutionLocation.Agent : BackupStorageExecutionLocation.Backend);
        if (!Enum.IsDefined(location) || (location == BackupStorageExecutionLocation.Agent &&
            (storageProvider != StorageProviderTypes.Local || owningAgentId is null || owningAgentId == Guid.Empty)))
            throw new ArgumentException("Agent replicas require a local provider and an owning agent.");
        ExecutionLocation = location;
        OwningAgentId = location == BackupStorageExecutionLocation.Agent ? owningAgentId : null;
        if (storageConnectionId == Guid.Empty) throw new ArgumentException("A storage connection identifier must not be empty.");
        StorageConnectionId = storageConnectionId ?? Guid.Empty;
        Id = id;
        TenantId = tenantId;
        ArtifactId = artifactId;
        StorageProvider = storageProvider;
        StorageTarget = storageTarget;
        Key = key;
        SizeBytes = sizeBytes;
        Checksum = checksum.ToLowerInvariant();
        ChecksumAlgorithm = checksumAlgorithm;
        VerificationState = verificationState;
        VerificationMethod = verificationMethod;
        CreatedAt = BackupGuard.Timestamp(createdAt);
        VerifiedAt = verifiedAt is { } verified ? BackupGuard.Timestamp(verified) : null;
    }
    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public Guid ArtifactId { get; private set; }
    public string StorageProvider { get; private set; }
    public BackupReplicaStatus Status { get; private set; } = BackupReplicaStatus.Available;
    public string StorageTarget { get; private set; }
    public BackupStorageExecutionLocation ExecutionLocation { get; private set; }
    public Guid? OwningAgentId { get; private set; }
    public Guid StorageConnectionId { get; private set; }
    public string Key { get; private set; }
    public long SizeBytes { get; private set; }
    public string Checksum { get; private set; }
    public string ChecksumAlgorithm { get; private set; }
    public string VerificationState { get; private set; }
    public string VerificationMethod { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public DateTimeOffset? DeleteRequestedAt { get; private set; }
    public BackupDeleteReason? DeleteReason { get; private set; }
    public Guid? DeleteRequestedByUserId { get; private set; }
    public DateTimeOffset? DeleteAfter { get; private set; }
    public int DeleteAttempts { get; private set; }
    public Guid? DeleteLeaseToken { get; private set; }
    public string? DeleteLeaseOwner { get; private set; }
    public DateTimeOffset? DeleteLeaseExpiresAt { get; private set; }
    public DateTimeOffset? LastDeleteAttemptAt { get; private set; }
    public DateTimeOffset? DeleteNextAttemptAt { get; private set; }
    public DateTimeOffset? DeleteAbandonedAt { get; private set; }
    public string? DeleteFailureCode { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }
    public Guid? DeleteOperationId { get; private set; }
    public Guid? DeleteAgentId { get; private set; }
    public Guid? DeleteCompletionToken { get; private set; }
    public bool? DeleteCompletionAbsenceVerified { get; private set; }
    public string? DeleteCompletionFailureCode { get; private set; }
    public bool AgentExecuted => ExecutionLocation == BackupStorageExecutionLocation.Agent || StorageProviderTypes.AgentExecuted(StorageProvider);

    public bool WaitingForAgent => AgentExecuted && Status == BackupReplicaStatus.Deleting && DeleteLeaseToken is null;

    public bool IsUsable => VerificationState == "Verified" && Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending;

    public bool IsRestorable(DateTimeOffset now) => VerificationState == "Verified" &&
        (Status == BackupReplicaStatus.Available || (Status == BackupReplicaStatus.DeletePending && DeleteAfter > now));

    public const string MissingVerificationMethod = "ObjectMissing";
    public const string DamagedVerificationMethod = "ContentDamaged";

    public bool MarkMissing(string method = MissingVerificationMethod)
    {
        if (VerificationState != "Verified" || Status is not (BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending)) return false;
        VerificationState = "Failed";
        VerificationMethod = method;
        VerifiedAt = null;
        return true;
    }

    public void Quarantine()
    {
        if (Status != BackupReplicaStatus.Available || VerificationState == "Verified")
            throw new InvalidOperationException("Only an unverified, untouched object can be quarantined.");
        Status = BackupReplicaStatus.Quarantined;
    }

    public void ReopenOrphan(DateTimeOffset now)
    {
        if (VerificationState == "Verified") throw new InvalidOperationException("A verified replica cannot become an orphan.");
        Status = BackupReplicaStatus.DeletePending;
        DeleteRequestedAt = BackupGuard.Timestamp(now);
        DeleteReason = BackupDeleteReason.RetentionExpired;
        DeleteRequestedByUserId = null;
        DeleteAfter = BackupGuard.Timestamp(now);
        DeleteLeaseToken = null;
        DeleteLeaseOwner = null;
        DeleteLeaseExpiresAt = null;
        DeleteNextAttemptAt = null;
        DeleteFailureCode = null;
        DeletedAt = null;
        DeleteAttempts = 0;
        DeleteAbandonedAt = null;
        DeleteOperationId = null;
        DeleteAgentId = null;
        ClearCompletion();
    }

    internal bool RequestDelete(DateTimeOffset now, BackupDeleteReason reason, TimeSpan grace, Guid? requestedBy)
    {
        if (Status != BackupReplicaStatus.Available) return false;
        if (!Enum.IsDefined(reason) || grace < TimeSpan.Zero) throw new ArgumentException("Invalid delete request.");
        Status = BackupReplicaStatus.DeletePending;
        DeleteRequestedAt = BackupGuard.Timestamp(now);
        DeleteReason = reason;
        DeleteRequestedByUserId = requestedBy;
        DeleteAfter = BackupGuard.Timestamp(now + grace);
        return true;
    }

    internal bool CancelDelete(BackupDeleteReason? onlyReason = null)
    {
        if (Status != BackupReplicaStatus.DeletePending || !WasVerified || (onlyReason is not null && DeleteReason != onlyReason)) return false;
        MakeAvailable();
        return true;
    }

    public bool WasVerified => VerificationState == "Verified" || VerificationMethod is MissingVerificationMethod or DamagedVerificationMethod;

    public bool RevokeUntouchedDispatch()
    {
        if (Status != BackupReplicaStatus.Deleting || DeleteOperationId is null || DeleteAttempts != 0 || DeleteLeaseToken is not null || !WasVerified) return false;
        MakeAvailable();
        DeleteOperationId = null;
        DeleteNextAttemptAt = null;
        DeleteFailureCode = null;
        return true;
    }

    internal bool ReturnWithheld()
    {
        if (Status is not (BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed) || ExecutionLocation != BackupStorageExecutionLocation.Backend
            || DeleteAbandonedAt is not null || !WasVerified) return false;
        MakeAvailable();
        DeleteAttempts = 0;
        DeleteOperationId = null;
        DeleteAgentId = null;
        DeleteNextAttemptAt = null;
        DeleteFailureCode = null;
        ClearLease();
        ClearCompletion();
        return true;
    }

    private void MakeAvailable()
    {
        Status = BackupReplicaStatus.Available;
        DeleteRequestedAt = null;
        DeleteReason = null;
        DeleteRequestedByUserId = null;
        DeleteAfter = null;
    }

    public bool TakeForTeardown(DateTimeOffset now, BackupDeleteReason reason, TimeSpan grace)
    {
        if (Status == BackupReplicaStatus.Deleted || DeleteReason == reason || DeleteAbandonedAt is not null
            || Status == BackupReplicaStatus.Deleting && DeleteLeaseExpiresAt > now) return false;
        var keepsDeadline = Status == BackupReplicaStatus.DeletePending && DeleteAfter < now + grace;
        Status = BackupReplicaStatus.DeletePending;
        DeleteReason = reason;
        DeleteRequestedByUserId = null;
        if (!keepsDeadline)
        {
            DeleteRequestedAt = BackupGuard.Timestamp(now);
            DeleteAfter = BackupGuard.Timestamp(now + grace);
        }
        DeleteAttempts = 0;
        DeleteOperationId = null;
        DeleteAgentId = null;
        DeleteNextAttemptAt = null;
        DeleteFailureCode = null;
        ClearLease();
        ClearCompletion();
        return true;
    }

    public bool IsDeletionDue(DateTimeOffset now) => Status switch
    {
        BackupReplicaStatus.DeletePending => DeleteAfter <= now,
        BackupReplicaStatus.DeleteFailed => DeleteNextAttemptAt <= now,
        BackupReplicaStatus.Deleting when WaitingForAgent => DeleteNextAttemptAt <= now,
        BackupReplicaStatus.Deleting => DeleteLeaseExpiresAt <= now,
        _ => false
    };

    public bool BeginDelete(Guid leaseToken, string owner, DateTimeOffset now, TimeSpan lease)
    {
        if (ExecutionLocation != BackupStorageExecutionLocation.Backend || DeleteOperationId is not null || !IsDeletionDue(now)) return false;
        BackupGuard.Id(leaseToken);
        BackupGuard.Text(owner, 128);
        if (lease <= TimeSpan.Zero) throw new ArgumentException("Invalid lease duration.");
        Status = BackupReplicaStatus.Deleting;
        DeleteLeaseToken = leaseToken;
        DeleteLeaseOwner = owner;
        DeleteLeaseExpiresAt = BackupGuard.Timestamp(now + lease);
        DeleteAttempts = checked(DeleteAttempts + 1);
        LastDeleteAttemptAt = BackupGuard.Timestamp(now);
        DeleteNextAttemptAt = null;
        return true;
    }

    public bool CompleteDelete(Guid leaseToken, DateTimeOffset now)
    {
        if (ExecutionLocation != BackupStorageExecutionLocation.Backend || DeleteOperationId is not null || Status != BackupReplicaStatus.Deleting || DeleteLeaseToken != leaseToken) return false;
        Status = BackupReplicaStatus.Deleted;
        DeletedAt = BackupGuard.Timestamp(now);
        ClearLease();
        DeleteNextAttemptAt = null;
        DeleteFailureCode = null;
        return true;
    }

    public bool FailDelete(Guid leaseToken, DateTimeOffset now, string failureCode, DateTimeOffset? nextAttemptAt)
    {
        if (ExecutionLocation != BackupStorageExecutionLocation.Backend || DeleteOperationId is not null || Status != BackupReplicaStatus.Deleting || DeleteLeaseToken != leaseToken) return false;
        BackupGuard.Reference(failureCode);
        if (nextAttemptAt < now) throw new ArgumentException("A retry cannot be scheduled in the past.");
        Status = BackupReplicaStatus.DeleteFailed;
        DeleteFailureCode = failureCode;
        DeleteNextAttemptAt = nextAttemptAt is { } next ? BackupGuard.Timestamp(next) : null;
        ClearLease();
        return true;
    }

    public bool WithholdDelete(string failureCode, DateTimeOffset? nextAttemptAt)
    {
        if (Status is not (BackupReplicaStatus.Deleting or BackupReplicaStatus.DeleteFailed) || DeleteAbandonedAt is not null) return false;
        BackupGuard.Reference(failureCode);
        Status = BackupReplicaStatus.DeleteFailed;
        DeleteFailureCode = failureCode;
        DeleteNextAttemptAt = nextAttemptAt is { } next ? BackupGuard.Timestamp(next) : null;
        ClearLease();
        return true;
    }

    public bool IsDeletionStopped => Status == BackupReplicaStatus.DeleteFailed && DeleteNextAttemptAt is null && DeleteAbandonedAt is null;

    public bool CanRetryDelete => IsDeletionStopped && ExecutionLocation == BackupStorageExecutionLocation.Backend && !AgentExecuted && DeleteOperationId is null;

    public bool RetryDelete(DateTimeOffset now)
    {
        if (!CanRetryDelete) return false;
        DeleteNextAttemptAt = BackupGuard.Timestamp(now);
        return true;
    }

    public bool AbandonDelete(DateTimeOffset now)
    {
        if ((Status != BackupReplicaStatus.DeleteFailed && !WaitingForAgent) || DeleteAbandonedAt is not null) return false;
        Status = BackupReplicaStatus.DeleteFailed;
        DeleteNextAttemptAt = null;
        DeleteAbandonedAt = BackupGuard.Timestamp(now);
        return true;
    }

    public bool MarkOwnerRevoked()
    {
        if (!WaitingForAgent) return false;
        Status = BackupReplicaStatus.DeleteFailed;
        DeleteFailureCode = BackupDeleteFailureCodes.AgentRevoked;
        DeleteNextAttemptAt = null;
        return true;
    }

    public bool DispatchAgentDeletion(Guid operationId, DateTimeOffset now, DateTimeOffset nextCheckAt)
    {
        if (!AgentExecuted || !IsDeletionDue(now)) return false;
        BackupGuard.Id(operationId);
        if (nextCheckAt <= now) throw new ArgumentException("A dispatch check must be scheduled in the future.");
        Status = BackupReplicaStatus.Deleting;
        DeleteOperationId ??= operationId;
        ClearLease();
        ClearCompletion();
        DeleteFailureCode = BackupDeleteFailureCodes.AgentUnavailable;
        DeleteNextAttemptAt = BackupGuard.Timestamp(nextCheckAt);
        return true;
    }

    public bool ClaimAgentDeletion(Guid operationId, Guid token, DateTimeOffset now, TimeSpan lease, Guid? agentId = null)
    {
        if (!AgentExecuted || Status != BackupReplicaStatus.Deleting ||
            (!WaitingForAgent && DeleteLeaseExpiresAt > now)) return false;
        BackupGuard.Id(operationId);
        BackupGuard.Id(token);
        var claimant = agentId ?? OwningAgentId ?? throw new ArgumentException("A claiming agent is required.", nameof(agentId));
        BackupGuard.Id(claimant);
        if (lease <= TimeSpan.Zero) throw new ArgumentException("Invalid lease duration.");
        DeleteOperationId ??= operationId;
        DeleteLeaseToken = token;
        DeleteAgentId = claimant;
        DeleteLeaseOwner = AgentLeaseOwner(claimant);
        DeleteLeaseExpiresAt = BackupGuard.Timestamp(now + lease);
        DeleteAttempts = checked(DeleteAttempts + 1);
        LastDeleteAttemptAt = BackupGuard.Timestamp(now);
        DeleteNextAttemptAt = null;
        DeleteFailureCode = null;
        ClearCompletion();
        return true;
    }

    public bool RenewAgentDeletion(Guid operationId, Guid token, DateTimeOffset now, TimeSpan lease)
    {
        if (!OwnsAgentDeletion(operationId, token, now)) return false;
        if (lease <= TimeSpan.Zero) throw new ArgumentException("Invalid lease duration.");
        DeleteLeaseExpiresAt = BackupGuard.Timestamp(now + lease);
        return true;
    }

    public bool CompleteAgentDeletion(Guid operationId, Guid token, DateTimeOffset now, bool absenceVerified,
        string? failureCode, DateTimeOffset? nextAttemptAt)
    {
        if (!OwnsAgentDeletion(operationId, token, now)) return false;
        if (absenceVerified == (failureCode is not null)) throw new ArgumentException("A deletion must prove absence or report a failure.");
        if (failureCode is not null) BackupGuard.Reference(failureCode);
        if (nextAttemptAt < now || (absenceVerified && nextAttemptAt is not null)) throw new ArgumentException("Invalid deletion retry.");
        Status = absenceVerified ? BackupReplicaStatus.Deleted : BackupReplicaStatus.DeleteFailed;
        DeletedAt = absenceVerified ? BackupGuard.Timestamp(now) : null;
        DeleteFailureCode = failureCode;
        DeleteNextAttemptAt = nextAttemptAt is { } next ? BackupGuard.Timestamp(next) : null;
        DeleteCompletionToken = token;
        DeleteCompletionAbsenceVerified = absenceVerified;
        DeleteCompletionFailureCode = failureCode;
        ClearLease();
        return true;
    }

    public static string AgentLeaseOwner(Guid agentId) => $"agent:{agentId:N}";

    public bool SameAgentCompletion(Guid operationId, Guid token, bool absenceVerified, string? failureCode) =>
        AgentExecuted && DeleteOperationId == operationId &&
        DeleteCompletionToken == token && DeleteCompletionAbsenceVerified == absenceVerified && DeleteCompletionFailureCode == failureCode;

    private bool OwnsAgentDeletion(Guid operationId, Guid token, DateTimeOffset now) =>
        AgentExecuted && Status == BackupReplicaStatus.Deleting &&
        DeleteOperationId == operationId && DeleteLeaseToken == token && DeleteLeaseExpiresAt > now;

    private void ClearCompletion()
    {
        DeleteCompletionToken = null;
        DeleteCompletionAbsenceVerified = null;
        DeleteCompletionFailureCode = null;
    }

    private void ClearLease()
    {
        DeleteLeaseToken = null;
        DeleteLeaseOwner = null;
        DeleteLeaseExpiresAt = null;
    }

    internal bool SameResult(BackupReplica other) => StorageProvider == other.StorageProvider && StorageTarget == other.StorageTarget &&
        ExecutionLocation == other.ExecutionLocation && OwningAgentId == other.OwningAgentId &&
        Key == other.Key && SizeBytes == other.SizeBytes && Checksum == other.Checksum && ChecksumAlgorithm == other.ChecksumAlgorithm &&
        VerificationState == other.VerificationState && VerificationMethod == other.VerificationMethod && CreatedAt == other.CreatedAt && VerifiedAt == other.VerifiedAt;
}
