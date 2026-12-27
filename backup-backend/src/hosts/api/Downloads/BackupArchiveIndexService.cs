using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Encryption;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.Api.Downloads;

public sealed class BackupArchiveIndexService(
    BackupArchiveIndexCache cache,
    BackupArchiveLoadGate gate,
    IServiceScopeFactory scopes,
    TimeSpan? loadTimeout = null)
{
    private readonly TimeSpan _loadTimeout = loadTimeout ?? TimeSpan.FromSeconds(60);

    public Task<BackupArchiveIndex> GetOrLoadAsync(
        TenantId tenantId,
        BackupArtifact artifact,
        BackupReplica replica,
        bool encrypted,
        CancellationToken cancellationToken)
    {
        var key = BackupArchiveAccess.CacheKey(tenantId, artifact.Id, replica.Checksum);
        return cache.GetOrLoadAsync(key, async _ =>
        {
            using var loadCts = new CancellationTokenSource(_loadTimeout);
            try
            {
                using var loadLease = await gate.EnterAsync(tenantId.Value.ToString("N"), loadCts.Token).ConfigureAwait(false);
                using var scope = scopes.CreateScope();
                var services = scope.ServiceProvider;
                var workspaceLease = await services.GetRequiredService<IWorkspaceOperationGate>()
                    .TryEnterAsync(tenantId, loadCts.Token).ConfigureAwait(false);
                if (workspaceLease is null) throw new BackupArchiveException("storage_moving");
                await using (workspaceLease)
                {
                    var provider = services.GetRequiredService<IBackupStorageResolver>()
                        .Resolve(tenantId, replica.StorageProvider, replica.StorageTarget);
                    if (provider is null || !provider.Capabilities.Supports(StorageCapabilityIds.Read))
                        throw new BackupArchiveException("replica_unavailable");
                    var keys = services.GetService<ITenantWrapKeyPlatformStore>();
                    if (encrypted && (keys is null || artifact.EncryptionKeyId is not { } keyId || artifact.EncryptionKeyVersion is not { } version
                        || artifact.EncryptionWrappedDekBase64 is null
                        || !await keys.OwnsKeyAsync(tenantId, keyId, version, loadCts.Token).ConfigureAwait(false)))
                    {
                        throw new BackupArchiveException("key_unavailable");
                    }
                    await using var source = await provider.OpenReadAsync(new StorageObjectKey(replica.Key), loadCts.Token).ConfigureAwait(false);
                    return await BackupArchive.LoadIndexAsync(source, encrypted, Unwrap(keys), loadCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (loadCts.IsCancellationRequested)
            {
                throw new BackupArchiveException("try_again_later");
            }
            catch (TenantWrapKeyUnavailableException)
            {
                throw new BackupArchiveException("key_unavailable");
            }
            catch (StorageException exception) when (exception.Kind == StorageFailureKind.NotFound)
            {
                throw new BackupArchiveException("replica_unavailable");
            }
            catch (StorageException exception) when (exception.Kind == StorageFailureKind.IntegrityMismatch)
            {
                throw new BackupArchiveException("integrity_mismatch");
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new BackupArchiveException("replica_unavailable");
            }
        }, cancellationToken);

        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? Unwrap(ITenantWrapKeyPlatformStore? keys) => encrypted
            ? (_, token) => (keys ?? throw new TenantWrapKeyUnavailableException()).UnwrapDekAsync(tenantId, "browse", artifact.Id,
                artifact.EncryptionKeyId!, Convert.FromBase64String(artifact.EncryptionWrappedDekBase64!), token)
            : null;
    }
}
