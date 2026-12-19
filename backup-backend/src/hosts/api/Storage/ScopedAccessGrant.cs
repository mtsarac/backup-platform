using BackupPlatform.Application.Agents;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Storage;

internal enum AccessGrantOperation
{
    Backup,
    AbortCleanup,
    Restore,
    Download,
    ReplicaRepairSource,
    ReplicaRepairTarget,
    ReplicaDeletion
}

internal enum AccessGrantMethod
{
    Get,
    Head,
    Put,
    Delete,
    CreateMultipartUpload,
    UploadPart,
    CompleteMultipartUpload,
    AbortMultipartUpload
}

internal enum AccessGrantRefusalReason
{
    LeaseConflict,
    DestinationMismatch,
    Expiry,
    FeatureDisabled
}

internal sealed record AccessGrantAudit(
    TenantId? TenantId,
    Guid? AgentId,
    AccessGrantOperation Operation,
    Guid? DestinationConnectionId,
    Guid? RunId,
    Guid? OperationId,
    DateTimeOffset? ExpiresAt,
    AccessGrantRefusalReason? RefusalReason)
{
    public string TargetId =>
        (OperationId ?? RunId ?? DestinationConnectionId ?? TenantId?.Value)?.ToString("D") ?? "unattributed";
}

internal sealed record ScopedAccessGrant(
    TenantId TenantId,
    AgentId AgentId,
    AccessGrantOperation Operation,
    string ObjectKey,
    StorageConnection Destination,
    Guid? RunId,
    Guid? OperationId,
    Guid? LeaseToken,
    DateTimeOffset ExpiresAt,
    IReadOnlySet<AccessGrantMethod> AllowedMethods)
{
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromMinutes(10);

    public static ScopedAccessGrant Create(AccessGrantOperation operation, AgentIdentity identity, StorageConnection destination,
        string objectKey, Guid? runId, Guid? operationId, Guid? leaseToken, DateTimeOffset? leaseExpiresAt, DateTimeOffset now) =>
        new(identity.TenantId, identity.AgentId, operation, objectKey, destination, runId, operationId, leaseToken,
            EffectiveExpiry(now, leaseExpiresAt), MethodsFor(operation));
    public AccessGrantAudit Audit => new(TenantId, AgentId.Value, Operation, Destination.Id, RunId, OperationId, ExpiresAt, null);

    public static DateTimeOffset EffectiveExpiry(DateTimeOffset now, DateTimeOffset? leaseExpiresAt)
    {
        var cap = now + MaximumLifetime;
        return leaseExpiresAt is { } lease && lease < cap ? lease : cap;
    }

    public static IReadOnlySet<AccessGrantMethod> MethodsFor(AccessGrantOperation operation) => operation switch
    {
        AccessGrantOperation.Backup => new HashSet<AccessGrantMethod>
        {
            AccessGrantMethod.Put, AccessGrantMethod.Head, AccessGrantMethod.CreateMultipartUpload,
            AccessGrantMethod.UploadPart, AccessGrantMethod.CompleteMultipartUpload, AccessGrantMethod.AbortMultipartUpload
        },
        AccessGrantOperation.AbortCleanup => new HashSet<AccessGrantMethod>
        {
            AccessGrantMethod.Delete, AccessGrantMethod.AbortMultipartUpload
        },
        AccessGrantOperation.Restore or AccessGrantOperation.Download or AccessGrantOperation.ReplicaRepairSource =>
            new HashSet<AccessGrantMethod> { AccessGrantMethod.Get, AccessGrantMethod.Head },
        AccessGrantOperation.ReplicaRepairTarget => new HashSet<AccessGrantMethod>
        {
            AccessGrantMethod.Put, AccessGrantMethod.Head, AccessGrantMethod.CreateMultipartUpload,
            AccessGrantMethod.UploadPart, AccessGrantMethod.CompleteMultipartUpload, AccessGrantMethod.AbortMultipartUpload,
            AccessGrantMethod.Delete
        },
        AccessGrantOperation.ReplicaDeletion => new HashSet<AccessGrantMethod> { AccessGrantMethod.Delete },
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };
}

internal sealed record AccessGrantRefusal(
    AccessGrantRefusalReason Reason,
    AccessGrantOperation Operation,
    TenantId? TenantId = null,
    AgentId? AgentId = null,
    Guid? DestinationConnectionId = null,
    Guid? RunId = null,
    Guid? OperationId = null)
{
    public AccessGrantAudit Audit => new(TenantId, AgentId?.Value, Operation, DestinationConnectionId, RunId, OperationId, null, Reason);
}
