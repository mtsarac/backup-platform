using BackupPlatform.Domain.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;
using BackupPlatform.Application.Storage;

namespace BackupPlatform.Application.Backups;

public sealed record RetentionCycleResult(int ArtifactsExamined, int ReplicasMarkedForDeletion, int DeletionsClaimed, int Deleted, int Failed, int LeaseLost);

public interface IRetentionClock
{
    Task<DateTimeOffset> NowAsync(DateTimeOffset callerNow, CancellationToken cancellationToken);
    DateTimeOffset Resolve(DateTimeOffset databaseNow, DateTimeOffset callerNow);
}

public sealed class RetentionScanState
{
    public Guid? AfterJobId { get; set; }
}

public interface IStoredObjectProbe
{
    Task<bool> IsStoredAsync(BackupReplica replica, CancellationToken cancellationToken);
}

public sealed class StorageObjectProbe(IBackupStorageResolver storages, ILogger<StorageObjectProbe> logger) : IStoredObjectProbe
{
    private const int FirstBytes = 16;

    public async Task<bool> IsStoredAsync(BackupReplica replica, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replica);
        try
        {
            if (storages.Resolve(replica.TenantId, replica.StorageProvider, replica.StorageTarget) is not { } provider
                || !StorageObjectKey.TryCreate(replica.Key, out var key) || key is null
                || await provider.GetMetadataAsync(key, cancellationToken) is not { } metadata || metadata.SizeBytes != replica.SizeBytes) return false;
            await using var content = await provider.OpenReadAsync(key, cancellationToken);
            return await content.ReadAsync(new byte[FirstBytes], cancellationToken) > 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Backup replica {ReplicaId} could not be confirmed and is treated as not stored: {ErrorType}.", replica.Id, exception.GetType().Name);
            return false;
        }
    }
}

public sealed class BackupRetentionService(
    IBackupRetentionPlatformStore store, IBackupStorageResolver storages, BackupRetentionOptions options, BackupNodeIdentity node, TimeProvider time,
    IWorkspaceOperationGate gate, ILogger<BackupRetentionService> logger, RetentionScanState? scan = null)
{
    public async Task<RetentionCycleResult> RunCycleAsync(CancellationToken cancellationToken)
    {
        var position = scan ?? new RetentionScanState();
        int examined = 0, marked = 0, claimed = 0, deleted = 0, failed = 0, leaseLost = 0;

        for (var batch = 0; batch < options.MaxBatchesPerCycle; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var applied = await store.ApplyExpiredRetentionAsync(time.GetUtcNow(), options.BatchSize, cancellationToken, position.AfterJobId);
            position.AfterJobId = applied.Next;
            examined += applied.ArtifactsExamined;
            marked += applied.ReplicasMoved;
            if (applied.Next is null) break;
        }

        for (var batch = 0; batch < options.MaxBatchesPerCycle; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var claims = await store.ClaimDueDeletionsAsync(node.Value, time.GetUtcNow(), options.DeleteLeaseDuration, options.BatchSize, cancellationToken);
            claimed += claims.Count;
            foreach (var claim in claims)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (await DeleteAsync(claim, cancellationToken))
                {
                    case Outcome.Deleted: deleted++; break;
                    case Outcome.Failed: failed++; break;
                    case Outcome.LeaseLost: leaseLost++; break;
                }
            }

            if (claims.Count < options.BatchSize) break;
        }

        return new RetentionCycleResult(examined, marked, claimed, deleted, failed, leaseLost);
    }

    public async Task<int> PruneScheduleOccurrencesAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow() - options.ScheduleOccurrenceHistoryRetention;
        var total = 0;
        for (var batch = 0; batch < options.MaxBatchesPerCycle; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var removed = await store.PruneScheduleOccurrencesAsync(cutoff, options.ScheduleOccurrencePruneBatchSize, cancellationToken);
            total += removed;
            if (removed < options.ScheduleOccurrencePruneBatchSize) break;
        }

        return total;
    }

    private const string LeaseOver = "lease_over";

    private enum Outcome { Deleted, Failed, LeaseLost, Unrecorded }

    private async Task<Outcome> DeleteAsync(ClaimedReplicaDeletion claim, CancellationToken cancellationToken)
    {
        var failureCode = await TryDeletePhysicallyAsync(claim, cancellationToken);
        if (failureCode == LeaseOver)
        {
            logger.LogWarning("Backup replica {ReplicaId} was not deleted because its delete lease ran out first; it is claimed again.", claim.ReplicaId);
            return Outcome.LeaseLost;
        }
        try
        {
            if (failureCode is null)
            {
                if (await store.CompleteDeletionAsync(claim.ReplicaId, claim.LeaseToken, time.GetUtcNow(), cancellationToken)) return Outcome.Deleted;
                logger.LogWarning("Backup replica {ReplicaId} was deleted but its delete lease was taken over; the new owner records the outcome.", claim.ReplicaId);
                return Outcome.LeaseLost;
            }

            var now = time.GetUtcNow();
            logger.LogWarning("Backup replica {ReplicaId} delete attempt {Attempt} failed: {FailureCode}.", claim.ReplicaId, claim.Attempt, failureCode);
            DateTimeOffset? nextAttemptAt = BackupDeleteFailureCodes.NeedsOperator(failureCode) && claim.Attempt >= options.DeletePermanentFailureAttempts
                ? null : now + options.DeleteRetryDelay(claim.Attempt);
            if (nextAttemptAt is null) logger.LogWarning("Backup replica {ReplicaId} delete retries stopped after {Attempt} attempts: {FailureCode} needs an administrator.", claim.ReplicaId, claim.Attempt, failureCode);
            if (await store.FailDeletionAsync(claim.ReplicaId, claim.LeaseToken, now, failureCode, nextAttemptAt, cancellationToken)) return Outcome.Failed;
            logger.LogWarning("Backup replica {ReplicaId} delete lease was taken over before the failure could be recorded.", claim.ReplicaId);
            return Outcome.LeaseLost;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Could not record the delete outcome of backup replica {ReplicaId} (attempt {Attempt}, outcome {Outcome}): {ErrorType}. It is retried when its lease expires.",
                claim.ReplicaId, claim.Attempt, failureCode ?? "deleted", exception.GetType().Name);
            return Outcome.Unrecorded;
        }
    }

    private async Task<string?> TryDeletePhysicallyAsync(ClaimedReplicaDeletion claim, CancellationToken cancellationToken)
    {
        try
        {
            await using var operation = await gate.TryEnterAsync(claim.TenantId, cancellationToken);
            if (operation is null) return BackupDeleteFailureCodes.StorageMoving;
            var provider = storages.Resolve(claim.TenantId, claim.StorageProvider, claim.StorageTarget);
            if (provider is null) return BackupDeleteFailureCodes.StorageNotConfigured;
            if (!provider.Capabilities.Supports(StorageCapabilityIds.Delete)) return BackupDeleteFailureCodes.DeleteNotSupported;
            if (!provider.Capabilities.Supports(StorageCapabilityIds.VerifyAbsence)) return BackupDeleteFailureCodes.DeleteNotVerified;
            if (!StorageObjectKey.TryCreate(claim.Key, out var key) || key is null) return BackupDeleteFailureCodes.InvalidLocation;

            var asked = time.GetTimestamp();
            if (await store.RemainingDeletionLeaseAsync(claim.ReplicaId, claim.LeaseToken, time.GetUtcNow(), cancellationToken) is not { } granted
                || granted - time.GetElapsedTime(asked) is var remaining && remaining <= TimeSpan.Zero) return LeaseOver;
            using var lease = new CancellationTokenSource(remaining, time);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.Token);
            try
            {
                await provider.DeleteAsync(key, bounded.Token);
                if (await provider.ExistsAsync(key, bounded.Token))
                {
                    return BackupDeleteFailureCodes.DeleteNotVerified;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && lease.IsCancellationRequested)
            {
                return LeaseOver;
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (StorageException exception)
        {
            var code = exception.Kind switch
            {
                StorageFailureKind.AccessDenied or StorageFailureKind.AuthenticationFailed or StorageFailureKind.FolderIsLink => BackupDeleteFailureCodes.AccessDenied,
                StorageFailureKind.NetworkDenied => BackupDeleteFailureCodes.NetworkDenied,
                StorageFailureKind.HostKeyMismatch => BackupDeleteFailureCodes.HostKeyMismatch,
                StorageFailureKind.InvalidConfiguration or StorageFailureKind.NotFound or StorageFailureKind.NetworkUnavailable or StorageFailureKind.Timeout => BackupDeleteFailureCodes.StorageUnavailable,
                StorageFailureKind.Io or StorageFailureKind.InsufficientSpace => BackupDeleteFailureCodes.IoError,
                StorageFailureKind.NotSupported => BackupDeleteFailureCodes.DeleteNotSupported,
                _ => BackupDeleteFailureCodes.Unexpected
            };
            if (code == BackupDeleteFailureCodes.Unexpected)
                logger.LogWarning("Backup replica {ReplicaId} delete failed with {ExceptionType}: [message redacted].", claim.ReplicaId, exception.GetType().Name);
            return code;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Backup replica {ReplicaId} delete failed with {ExceptionType}: [message redacted].", claim.ReplicaId, exception.GetType().Name);
            return BackupDeleteFailureCodes.Unexpected;
        }
    }
}
