using BackupPlatform.Contracts.Backups;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Application.Backups;

public sealed record StorageSweepReport(
    int Examined, int Unrecognized, int KeptReferenced, int KeptYoung, int KeptActive, int OrphansDeleted, int PartialUploadsDeleted, int Failed,
    int StoragesUnavailable, bool Truncated);

public sealed class BackupStorageSweeper(
    IBackupRetentionPlatformStore store, IBackupStorageResolver storages, BackupRetentionOptions options, TimeProvider time, ILogger<BackupStorageSweeper> logger)
{
    private const int ChunkSize = 200;

    public async Task<StorageSweepReport> SweepAsync(CancellationToken cancellationToken)
    {
        var tally = new Tally();
        var now = time.GetUtcNow();
        foreach (var storage in storages.ManagedStorages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!storage.Provider.Capabilities.Supports(StorageCapabilityIds.Enumerate))
            {
                tally.StoragesUnavailable++;
                logger.LogWarning("Storage {Storage} cannot be enumerated; it is not swept.", storage.Name);
                continue;
            }

            await SweepStorageAsync(storage, now, tally, cancellationToken);
            if (tally.Truncated) break;
        }

        return tally.ToReport();
    }

    private async Task SweepStorageAsync(BackupManagedStorage storage, DateTimeOffset now, Tally tally, CancellationToken cancellationToken)
    {
        await RecoverPendingCleanupsAsync(storage, now, tally, cancellationToken);
        if (tally.Truncated) return;

        var enumerateBefore = now - (options.OrphanMinimumAge < options.PartialUploadMinimumAge ? options.OrphanMinimumAge : options.PartialUploadMinimumAge);
        var chunk = new List<StorageEntry>(ChunkSize);
        IAsyncEnumerator<StorageEntry>? enumerator = null;
        try
        {
            while (true)
            {
                bool more;
                try
                {
                    enumerator ??= storage.Provider.EnumerateAsync(null, enumerateBefore, cancellationToken).GetAsyncEnumerator(cancellationToken);
                    more = await enumerator.MoveNextAsync();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    tally.StoragesUnavailable++;
                    logger.LogWarning("Storage {Storage} could not be enumerated ({Failure}); the entries seen so far are still processed.", storage.Name, Describe(exception));
                    break;
                }

                if (!more) break;
                chunk.Add(enumerator!.Current);
                if (chunk.Count < ChunkSize) continue;
                await ProcessChunkAsync(storage, chunk, now, tally, cancellationToken);
                chunk.Clear();
                if (tally.Truncated) return;
            }

            await ProcessChunkAsync(storage, chunk, now, tally, cancellationToken);
        }
        finally
        {
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync(); }
                catch (Exception exception) when (exception is not OperationCanceledException) {  }
            }
        }
    }

    private async Task RecoverPendingCleanupsAsync(BackupManagedStorage storage, DateTimeOffset now, Tally tally, CancellationToken cancellationToken)
    {
        var pending = await store.ListPendingSweptDeletionsAsync(
            storage.ProviderId.Value, storage.Name, storage.TenantScope, now, ChunkSize, cancellationToken);
        if (pending.Count == 0) return;

        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tally.Deleted >= options.MaxSweepDeletionsPerRun)
            {
                tally.Truncated = true;
                return;
            }

            var claimed = await store.ClaimPendingSweptDeletionAsync(
                item.Id, storage.TenantScope, now, options.DeleteLeaseDuration, cancellationToken);
            if (claimed is null) continue;

            await FinalizeCleanupAsync(storage, claimed, tally, cancellationToken);
        }
    }

    private async Task ProcessChunkAsync(BackupManagedStorage storage, List<StorageEntry> chunk, DateTimeOffset now, Tally tally, CancellationToken cancellationToken)
    {
        if (chunk.Count == 0) return;
        var providerId = storage.ProviderId.Value;

        var candidates = new List<(StorageEntry Entry, ManagedStorageKey Key)>();
        foreach (var entry in chunk)
        {
            tally.Examined++;
            if (!ManagedBackupLayout.TryParseStorageKey(entry.Key.Value, out var key) || key is null
                || key.IsPartial != (entry.Kind == StorageEntryKind.UnpublishedUpload)
                || (storage.TenantScope is { } scope && scope.Value != key.TenantId))
            {
                tally.Unrecognized++;
                continue;
            }

            var youngest = now - (key.IsPartial ? options.PartialUploadMinimumAge : options.OrphanMinimumAge);
            if (entry.LastModifiedUtc >= youngest)
            {
                tally.KeptYoung++;
                continue;
            }

            if (key.IsPartial && entry.InUse == true)
            {
                tally.KeptActive++;
                continue;
            }

            candidates.Add((entry, key));
        }

        if (candidates.Count == 0) return;

        var objectKeys = candidates.Where(c => !c.Key.IsPartial).Select(c => c.Entry.Key.Value).ToArray();
        var referenced = objectKeys.Length == 0
            ? new HashSet<string>()
            : await store.FindReferencedKeysAsync(providerId, objectKeys, cancellationToken);
        var attemptIds = candidates.Where(c => c.Key.IsPartial || !referenced.Contains(c.Entry.Key.Value)).Select(c => c.Key.AttemptId).Distinct().ToArray();
        var activity = attemptIds.Length == 0
            ? new Dictionary<Guid, BackupAttemptActivity>()
            : await store.GetAttemptActivityAsync(attemptIds, cancellationToken);

        foreach (var (entry, key) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!key.IsPartial && referenced.Contains(entry.Key.Value))
            {
                tally.KeptReferenced++;
                continue;
            }

            if (!activity.TryGetValue(key.AttemptId, out var attempt)
                || attempt.TenantId.Value != key.TenantId || attempt.JobId != key.JobId || attempt.RunId != key.RunId)
            {
                tally.Unrecognized++;
                continue;
            }

            if (attempt.RunIsActive || attempt.AttemptIsLive || attempt.RepairIsActive)
            {
                tally.KeptActive++;
                continue;
            }

            if (tally.Deleted >= options.MaxSweepDeletionsPerRun)
            {
                tally.Truncated = true;
                return;
            }

            if (!key.IsPartial && (await store.FindReferencedKeysAsync(providerId, [entry.Key.Value], cancellationToken)).Contains(entry.Key.Value))
            {
                tally.KeptReferenced++;
                continue;
            }

            await DeleteAsync(storage, entry, key, tally, cancellationToken);
        }
    }

    private async Task DeleteAsync(BackupManagedStorage storage, StorageEntry entry, ManagedStorageKey key, Tally tally, CancellationToken cancellationToken)
    {
        var claimed = await store.BeginSweptDeletionAsync(
            storage.ProviderId.Value, storage.Name, storage.TenantScope, key, entry.Key.Value, time.GetUtcNow(), options.DeleteLeaseDuration, cancellationToken);
        if (claimed is null)
        {
            return;
        }

        await FinalizeCleanupAsync(storage, claimed, tally, cancellationToken);
    }

    private async Task FinalizeCleanupAsync(BackupManagedStorage storage, ClaimedStorageCleanup cleanup, Tally tally, CancellationToken cancellationToken)
    {
        var storageKey = new StorageObjectKey(cleanup.Key);
        try
        {
            if (!storage.Provider.Capabilities.Supports(StorageCapabilityIds.VerifyAbsence))
            {
                tally.Failed++;
                return;
            }

            await storage.Provider.DeleteAsync(storageKey, cancellationToken);
            if (await storage.Provider.ExistsAsync(storageKey, cancellationToken))
            {
                tally.Failed++;
                return;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            tally.Failed++;
            logger.LogWarning("Could not delete a leftover file of backup attempt {AttemptId} from storage {Storage}: {Failure}.", cleanup.AttemptId, storage.Name, Describe(exception));
            return;
        }

        var completed = await store.CompleteSweptDeletionAsync(cleanup.Id, cleanup.LeaseToken, time.GetUtcNow(), cancellationToken);
        if (!completed)
        {
            tally.Failed++;
            return;
        }

        if (cleanup.IsPartial) tally.PartialUploadsDeleted++;
        else tally.OrphansDeleted++;
        logger.LogInformation("Deleted {Kind} of backup attempt {AttemptId} from storage {Storage}.", cleanup.IsPartial ? "an unpublished upload" : "an orphaned backup file", cleanup.AttemptId, storage.Name);
    }

    private static string Describe(Exception exception) => exception is StorageException storage ? $"storage failure {storage.Kind}" : exception.GetType().Name;

    private sealed class Tally
    {
        public int Examined, Unrecognized, KeptReferenced, KeptYoung, KeptActive, OrphansDeleted, PartialUploadsDeleted, Failed, StoragesUnavailable;
        public bool Truncated;

        public int Deleted => OrphansDeleted + PartialUploadsDeleted;

        public StorageSweepReport ToReport() =>
            new(Examined, Unrecognized, KeptReferenced, KeptYoung, KeptActive, OrphansDeleted, PartialUploadsDeleted, Failed, StoragesUnavailable, Truncated);
    }
}
