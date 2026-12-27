using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Encryption;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace BackupPlatform.Api.Downloads;

public static class BackupArchiveAccess
{
    public const string CentralProvider = "central";

    public static string CacheKey(TenantId tenantId, Guid artifactId, string checksum) =>
        $"{tenantId.Value:N}:{artifactId:N}:{checksum}";

    public static async Task<(BackupArtifact Artifact, BackupReplica Replica, IStorageProvider Provider, bool Encrypted)> ResolveAsync(
        TenantId tenantId, Guid artifactId, IDownloadStore store, IBackupStorageResolver storage, ITenantWrapKeyOperations? keys, CancellationToken cancellationToken)
    {
        var artifact = await store.GetArtifactAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false)
            ?? throw new BackupArchiveException("artifact_not_found");
        if (BackupArtifactEngine.Read(artifact.SourceMetadataJson) != DatabaseEngines.FileSystem)
            throw new BackupArchiveException("not_a_file_backup");
        var replica = artifact.Replicas
            .Where(item => item.TenantId == tenantId && item.ArtifactId == artifactId
                && item.StorageProvider == CentralProvider && item.ExecutionLocation == BackupStorageExecutionLocation.Backend
                && item.Status == BackupReplicaStatus.Available && item.VerificationState == "Verified"
                && item.Checksum == artifact.ArtifactChecksum && item.SizeBytes == artifact.SizeBytes)
            .OrderByDescending(item => item.CreatedAt).FirstOrDefault()
            ?? throw new BackupArchiveException("replica_unavailable");
        if (replica.StorageProvider != CentralProvider)
            throw new BackupArchiveException("replica_unavailable");
        var provider = storage.Resolve(tenantId, replica.StorageProvider, replica.StorageTarget);
        if (provider is null || !provider.Capabilities.Supports(StorageCapabilityIds.Read))
            throw new BackupArchiveException("replica_unavailable");
        var encrypted = artifact.Format == BackupArtifact.BpeFormat;
        if (encrypted && (keys is null || artifact.EncryptionKeyId is not { } keyId || artifact.EncryptionKeyVersion is not { } version
            || artifact.EncryptionWrappedDekBase64 is null
            || !await keys.OwnsKeyAsync(tenantId, keyId, version, cancellationToken).ConfigureAwait(false)))
        {
            throw new BackupArchiveException("key_unavailable");
        }
        return (artifact, replica, provider, encrypted);
    }

    public static IResult Error(BackupArchiveException exception) => exception.Code switch
    {
        "artifact_not_found" or "path_not_found" => Results.NotFound(new { error = exception.Code }),
        "invalid_request" or "invalid_path" or "selection_too_large" => Results.UnprocessableEntity(new { error = exception.Code }),
        "forbidden" => Results.Json(new { error = exception.Code }, statusCode: StatusCodes.Status403Forbidden),
        "key_unavailable" or "replica_unavailable" or "integrity_mismatch" or "archive_damaged"
            or "backup_too_large_to_browse" or "storage_moving" or "not_a_file_backup" or "try_again_later"
            => Results.Conflict(new { error = exception.Code }),
        _ => Results.Json(new { error = "download_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable)
    };
}
