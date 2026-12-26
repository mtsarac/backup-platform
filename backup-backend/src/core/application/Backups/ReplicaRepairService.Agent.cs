using BackupPlatform.Domain.Storage;
using System.Reflection;
using BackupPlatform.Application.Agents;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Application.Backups;

public readonly record struct ReplicaRepairAccessTarget(Guid ConnectionId, string StorageProvider, string ObjectKey, DateTimeOffset LeaseExpiresAt, Guid AttemptId = default);

public sealed partial class ReplicaRepairService
{
    private const int MaxFailureReasonLength = 512;

    private static readonly HashSet<string> KnownFailureCodes = typeof(ReplicaRepairFailureCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToHashSet(StringComparer.Ordinal);

    public async Task<ReplicaRepairTaskSnapshot?> ClaimForAgentAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var claimed = await platformStore.ClaimAgentRepairAsync(identity, now, DefaultLeaseDuration, cancellationToken);
        if (claimed is null) return null;
        var leaseToken = claimed.LeaseToken!.Value;

        try
        {
            if (claimed.StorageConnectionId == Guid.Empty)
            {
                await FailOrRetryAsync(platformStore, claimed, leaseToken, ReplicaRepairFailureCodes.DestinationNotConfigured,
                    "Destination storage connection is not configured.", CancellationToken.None);
                return null;
            }

            var admission = await platformStore.AdmitRepairAsync(claimed.TenantId, claimed.ArtifactId, claimed.StorageConnectionId, claimed.StorageProvider,
                now, cancellationToken, excludeOperationId: claimed.Id);
            if (!admission.Allowed || admission.Artifact is null || admission.TargetDestination is null)
            {
                await AuditRefusalAsync(platformStore, claimed.TenantId, claimed.ArtifactId, claimed.StorageConnectionId, claimed.Id,
                    admission.DenialCode, claimed.RequestedByUserId, CancellationToken.None);
                await FailOrRetryAsync(platformStore, claimed, leaseToken, admission.DenialCode ?? ReplicaRepairFailureCodes.InternalError,
                    admission.DenialReason ?? "Admission re-evaluation failed.", CancellationToken.None);
                return null;
            }

            var candidates = admission.CandidateSources ?? [];
            var localTarget = claimed.StorageProvider == StorageProviderTypes.Local;
            var sources = candidates
                .Where(c => IsExternalSource(c) || !localTarget && IsLocalSourceOf(c, identity.AgentId.Value))
                .Select(c => IsExternalSource(c)
                    ? new ReplicaRepairSourceContract { ReplicaId = c.Id, StorageProvider = c.StorageProvider, StorageConnectionId = c.StorageConnectionId, StorageKey = c.Key }
                    : new ReplicaRepairSourceContract { ReplicaId = c.Id, StorageProvider = c.StorageProvider, StorageTarget = c.StorageTarget, StorageKey = c.Key })
                .ToList();
            if (sources.Count == 0)
            {
                await FailOrRetryAsync(platformStore, claimed, leaseToken,
                    candidates.Count > 0 ? ReplicaRepairFailureCodes.UnsupportedSource : ReplicaRepairFailureCodes.NoVerifiedSourceAvailable,
                    "No verified source replica is readable directly by an agent.", CancellationToken.None);
                return null;
            }

            return new ReplicaRepairTaskSnapshot
            {
                OperationId = claimed.Id,
                TenantId = claimed.TenantId.Value,
                AgentId = identity.AgentId.Value,
                ArtifactId = claimed.ArtifactId,
                LeaseToken = leaseToken,
                LeaseExpiresAt = claimed.LeaseExpiresAt!.Value,
                SizeBytes = admission.Artifact.SizeBytes,
                Checksum = admission.Artifact.ArtifactChecksum,
                Target = new ReplicaRepairTargetContract
                {
                    StorageProvider = admission.TargetDestination.StorageProvider,
                    StorageConnectionId = admission.TargetDestination.StorageConnectionId ?? claimed.StorageConnectionId,
                    StorageTarget = localTarget ? admission.TargetDestination.StorageTarget ?? StorageProviderTypes.Local : string.Empty
                },
                Sources = sources
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Agent repair claim {OperationId} failed unexpectedly.", claimed.Id);
            await FailOrRetryAsync(platformStore, claimed, leaseToken, ReplicaRepairFailureCodes.InternalError, "Repair claim failed unexpectedly.", CancellationToken.None);
            return null;
        }
    }

    public async Task<ReplicaRepairLeaseResponse?> RenewForAgentAsync(AgentIdentity identity, Guid operationId, Guid leaseToken, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (await LiveOperationAsync(identity, operationId, leaseToken, now, cancellationToken) is null) return null;
        var renewal = await platformStore.RenewLeaseAsync(identity.TenantId, operationId, leaseToken, now, DefaultLeaseDuration, cancellationToken);
        return renewal.Success
            ? new ReplicaRepairLeaseResponse { LeaseExpiresAt = now + DefaultLeaseDuration, CancellationRequested = renewal.CancellationRequested }
            : null;
    }

    public async Task<BackupMutationResult> PinForAgentAsync(AgentIdentity identity, Guid operationId, ReplicaRepairPinRequest request, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var operation = await LiveOperationAsync(identity, operationId, request.LeaseToken, now, cancellationToken);
        if (operation is null) return BackupMutationResult.Conflict;
        var source = (await platformStore.FindArtifactAsync(operation.TenantId, operation.ArtifactId, cancellationToken))?.Replicas
            .FirstOrDefault(replica => replica.Id == request.SourceReplicaId);
        if (source is null || !IsExternalSource(source) && !IsLocalSourceOf(source, identity.AgentId.Value))
            return BackupMutationResult.Conflict;

        var expectedKey = AgentTargetKey(source.Key, operationId, request.LeaseToken);
        if (!string.Equals(request.TargetKey, expectedKey, StringComparison.Ordinal))
            throw new ArgumentException("The target key is not this repair's lease-specific key.", nameof(request));

        return await platformStore.PinSourceAsync(identity.TenantId, operationId, request.LeaseToken, source.Id, expectedKey, now, cancellationToken)
            ? BackupMutationResult.Accepted
            : BackupMutationResult.Conflict;
    }

    public async Task<BackupMutationResult> ProgressForAgentAsync(AgentIdentity identity, Guid operationId, ReplicaRepairProgressRequest request, CancellationToken cancellationToken)
    {
        if (request.TransferredBytes < 0) throw new ArgumentException("Transferred bytes must not be negative.", nameof(request));
        var now = time.GetUtcNow();
        var operation = await LiveOperationAsync(identity, operationId, request.LeaseToken, now, cancellationToken);
        if (operation is null) return BackupMutationResult.Conflict;
        var transferred = operation.TotalBytes > 0 ? Math.Min(request.TransferredBytes, operation.TotalBytes) : request.TransferredBytes;
        return await platformStore.UpdateProgressAsync(identity.TenantId, operationId, request.LeaseToken, transferred, operation.TotalBytes, now, cancellationToken)
            ? BackupMutationResult.Accepted
            : BackupMutationResult.Conflict;
    }

    public async Task<bool> CanCleanupForAgentAsync(AgentIdentity identity, Guid operationId, ReplicaRepairCleanupRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TargetKey)) throw new ArgumentException("A target key is required.", nameof(request));
        var now = time.GetUtcNow();
        return await LiveOperationAsync(identity, operationId, request.LeaseToken, now, cancellationToken) is not null
            && await platformStore.CanCleanupTargetAsync(identity.TenantId, operationId, request.LeaseToken, request.TargetKey, now, cancellationToken);
    }

    public async Task<BackupMutationResult> CompleteForAgentAsync(
        AgentIdentity identity,
        Guid operationId,
        ReplicaRepairCompletionRequest request,
        Func<Guid, string, TaskStorageCatalogRecord, CancellationToken, Task> saveDriveRecord,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var leaseToken = request.LeaseToken;
        var operation = await LiveOperationAsync(identity, operationId, leaseToken, now, cancellationToken);
        if (operation is null) return BackupMutationResult.Conflict;

        switch (request.Outcome)
        {
            case ReplicaRepairOutcomes.Succeeded:
                return await SucceedForAgentAsync(identity, operation, request, saveDriveRecord, now, cancellationToken);

            case ReplicaRepairOutcomes.Failed:
                var code = request.FailureCode is { } reported && KnownFailureCodes.Contains(reported) ? reported : ReplicaRepairFailureCodes.InternalError;
                if (!await RecordAgentOrphanAsync(operation, request, now, cancellationToken)) return BackupMutationResult.Conflict;
                return await FailOrRetryAsync(platformStore, operation, leaseToken, code, Truncate(request.Reason), cancellationToken)
                    ? BackupMutationResult.Accepted
                    : BackupMutationResult.Conflict;

            case ReplicaRepairOutcomes.Cancelled:
                if (!await RecordAgentOrphanAsync(operation, request, now, cancellationToken)) return BackupMutationResult.Conflict;
                return await platformStore.CancelOperationAsync(operation.TenantId, operationId, leaseToken, time.GetUtcNow(), cancellationToken)
                    ? BackupMutationResult.Accepted
                    : BackupMutationResult.Conflict;

            case ReplicaRepairOutcomes.TargetConflict:
                return await platformStore.FailTargetConflictAsync(operation.TenantId, operationId, leaseToken, now, cancellationToken)
                    ? BackupMutationResult.Accepted
                    : BackupMutationResult.Conflict;

            default:
                throw new ArgumentException("Unknown repair outcome.", nameof(request));
        }
    }

    public async Task<ReplicaRepairAccessTarget?> ResolveAccessAsync(AgentIdentity identity, Guid operationId, Guid leaseToken, bool source, CancellationToken cancellationToken)
    {
        var operation = await LiveOperationAsync(identity, operationId, leaseToken, time.GetUtcNow(), cancellationToken);
        if (operation is null) return null;
        var leaseExpiresAt = operation.LeaseExpiresAt ?? time.GetUtcNow();
        if (!source)
        {
            if (!StorageProviderTypes.External(operation.StorageProvider) || operation.StorageConnectionId == Guid.Empty
                || operation.TargetKey is not { Length: > 0 } targetKey) return null;
            var artifact = await platformStore.FindArtifactAsync(operation.TenantId, operation.ArtifactId, cancellationToken);
            return artifact is null
                ? null
                : new ReplicaRepairAccessTarget(operation.StorageConnectionId, operation.StorageProvider, targetKey, leaseExpiresAt, artifact.AttemptId);
        }

        if (operation.TargetKey is null || operation.SourceReplicaId is not { } sourceId) return null;
        var replica = (await platformStore.FindArtifactAsync(operation.TenantId, operation.ArtifactId, cancellationToken))?.Replicas.FirstOrDefault(r => r.Id == sourceId);
        return replica is { StorageConnectionId: var connectionId } && connectionId != Guid.Empty
            && replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && StorageProviderTypes.External(replica.StorageProvider)
            && operation.TargetKey == AgentTargetKey(replica.Key, operation.Id, leaseToken)
                ? new ReplicaRepairAccessTarget(connectionId, replica.StorageProvider, replica.Key, leaseExpiresAt)
                : null;
    }

    private async Task<BackupMutationResult> SucceedForAgentAsync(
        AgentIdentity identity,
        ReplicaRepairOperation operation,
        ReplicaRepairCompletionRequest request,
        Func<Guid, string, TaskStorageCatalogRecord, CancellationToken, Task> saveDriveRecord,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<StorageVerificationMethod>(request.VerificationMethod, out var method) || !Enum.IsDefined(method)
            || !BackupVerificationMethods.ContentChecked.Contains(request.VerificationMethod, StringComparer.Ordinal))
            throw new ArgumentException("A verification method is required.", nameof(request));
        var isDrive = operation.StorageProvider == StorageProviderTypes.GoogleDrive;
        if (isDrive && string.IsNullOrWhiteSpace(request.DriveRecord?.FileId))
            throw new ArgumentException("A Google Drive target requires its object record.", nameof(request));
        if (string.IsNullOrEmpty(operation.TargetKey) || operation.StorageConnectionId == Guid.Empty) return BackupMutationResult.Conflict;
        var artifact = await platformStore.FindArtifactAsync(operation.TenantId, operation.ArtifactId, cancellationToken);
        if (artifact is null) return BackupMutationResult.Conflict;
        var source = artifact.Replicas.FirstOrDefault(replica => replica.Id == operation.SourceReplicaId);
        if (source is null || operation.TargetKey != AgentTargetKey(source.Key, operation.Id, request.LeaseToken))
            return BackupMutationResult.Conflict;

        var isLocal = operation.StorageProvider == StorageProviderTypes.Local;
        var volume = await ReplicaTargetAsync(operation, cancellationToken);

        if (isDrive) await saveDriveRecord(operation.StorageConnectionId, operation.TargetKey, request.DriveRecord!, cancellationToken);

        var newReplica = new BackupReplica(
            Guid.NewGuid(),
            operation.TenantId,
            artifact.Id,
            operation.StorageProvider,
            volume,
            operation.TargetKey,
            artifact.SizeBytes,
            artifact.ArtifactChecksum,
            artifact.ChecksumAlgorithm,
            "Verified",
            method.ToString(),
            now,
            now,
            isLocal ? BackupStorageExecutionLocation.Agent : BackupStorageExecutionLocation.Backend,
            owningAgentId: isLocal ? identity.AgentId.Value : null,
            storageConnectionId: operation.StorageConnectionId);
        try
        {
            await platformStore.CompleteOperationAsync(operation.TenantId, operation.Id, operation.LeaseToken!.Value, newReplica, time.GetUtcNow(), cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return BackupMutationResult.Conflict;
        }
        logger.LogInformation("Agent repair operation {OperationId} succeeded. Created replica {ReplicaId} on {Provider}:{Target}.",
            operation.Id, newReplica.Id, newReplica.StorageProvider, newReplica.StorageTarget);
        return BackupMutationResult.Accepted;
    }

    private async Task<bool> RecordAgentOrphanAsync(ReplicaRepairOperation operation, ReplicaRepairCompletionRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (request.OrphanKey is not { } orphanKey) return true;
        var orphanName = orphanKey[(orphanKey.LastIndexOf('/') + 1)..];
        if (operation.TargetKey is null || (orphanKey != operation.TargetKey
            && (!TemporaryObjectName.IsSibling(operation.TargetKey, orphanKey) || !ManagedBackupLayout.IsManagedPartialName(orphanName))))
            throw new ArgumentException("The orphan key is not this repair's target.", nameof(request));
        var artifact = await platformStore.FindArtifactAsync(operation.TenantId, operation.ArtifactId, cancellationToken);
        if (artifact is null) return false;
        await platformStore.RecordRepairOrphanAsync(operation.TenantId, artifact.Id, operation.StorageConnectionId, operation.StorageProvider,
            await ReplicaTargetAsync(operation, cancellationToken), orphanKey, artifact.SizeBytes, artifact.ArtifactChecksum, now, cancellationToken,
            quarantine: request.OrphanQuarantine);
        return true;
    }

    private async Task<ReplicaRepairOperation?> LiveOperationAsync(AgentIdentity identity, Guid operationId, Guid leaseToken, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var operation = await platformStore.FindOperationAsync(identity.TenantId, operationId, cancellationToken);
        return operation is { Status: ReplicaRepairStatus.InProgress } && operation.TenantId == identity.TenantId
            && operation.LeaseOwner == ReplicaRepairOperation.AgentLeaseOwner(identity.AgentId.Value) && operation.HasLease(leaseToken, now)
                ? operation
                : null;
    }

    private async Task<string> ReplicaTargetAsync(ReplicaRepairOperation operation, CancellationToken cancellationToken) =>
        operation.StorageProvider == StorageProviderTypes.Local
            ? (await platformStore.FindRunDestinationAsync(operation.TenantId, operation.ArtifactId, operation.StorageConnectionId, cancellationToken))?.StorageTarget ?? StorageProviderTypes.Local
            : operation.StorageConnectionId.ToString("D");

    private static bool IsExternalSource(BackupReplica replica) =>
        replica.ExecutionLocation == BackupStorageExecutionLocation.Backend && replica.StorageConnectionId != Guid.Empty && StorageProviderTypes.External(replica.StorageProvider);

    private static bool IsLocalSourceOf(BackupReplica replica, Guid agentId) =>
        replica.ExecutionLocation == BackupStorageExecutionLocation.Agent && replica.OwningAgentId == agentId;

    private static string AgentTargetKey(string sourceKey, Guid operationId, Guid leaseToken)
    {
        var slash = sourceKey.LastIndexOf('/');
        var fileName = ManagedBackupLayout.RepairFileName(operationId, leaseToken);
        return slash >= 0 ? $"{sourceKey[..slash]}/{fileName}" : fileName;
    }

    private static string? Truncate(string? reason) =>
        reason is { Length: > MaxFailureReasonLength } ? reason[..MaxFailureReasonLength] : reason;
}
