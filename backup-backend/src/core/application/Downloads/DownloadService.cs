using BackupPlatform.Domain.Storage;
using System.Buffers;
using System.Security.Cryptography;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Tenancy;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Application.Downloads;

public sealed record ReplicaDownloadAvailability(Guid ReplicaId, string StorageProvider, string StorageTarget, bool Available, string? Reason);
public sealed record DownloadAvailability(bool Available, string? Reason, IReadOnlyList<ReplicaDownloadAvailability> Replicas, string Checksum, long SizeBytes, string? Engine = DatabaseEngines.MsSql,
    string Format = BackupArtifact.PlainFormat);
public sealed record PrepareDownloadRequest(Guid? ReplicaId = null, bool Decrypt = false, Guid? ShareId = null,
    IReadOnlyList<string>? Paths = null);
public sealed record PreparedDownload(Guid SessionId, string DownloadUrl, string Filename, string Checksum, long SizeBytes, bool Decrypted = false, bool Direct = false, int? FileCount = null, int? SkippedEntries = null);
public sealed record DownloadStatus(Guid SessionId, string State, string? FailureCode, long TransferredBytes, bool Direct = false);
public sealed class DownloadUnavailableException(string code) : Exception("The backup cannot be downloaded.") { public string Code { get; } = code; }

public sealed class DownloadService(IDownloadStore store, IBackupStorageResolver storage, IAgentDownloadSource agentSource,
    TimeProvider time, ILogger<DownloadService> logger, ITenantWrapKeyStore? wrapKeys = null, IReplicaMissingReporter? missing = null, ICentralAuthorizationService? centralAuth = null)
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(15);

    public async Task<DownloadAvailability?> GetAvailabilityAsync(TenantId tenantId, Guid artifactId, CancellationToken cancellationToken, bool reportMissing = false)
    {
        var artifact = await store.GetArtifactAsync(tenantId, artifactId, cancellationToken);
        if (artifact is null) return null;
        var replicas = new List<ReplicaDownloadAvailability>(artifact.Replicas.Count);
        foreach (var replica in artifact.Replicas)
        {
            var reason = await GetReasonAsync(artifact, replica, reportMissing, cancellationToken);
            replicas.Add(new ReplicaDownloadAvailability(replica.Id, replica.StorageProvider, replica.StorageTarget, reason is null, reason));
        }
        var available = replicas.Any(replica => replica.Available);
        return new DownloadAvailability(available, available ? null : replicas.FirstOrDefault()?.Reason ?? "replica_unavailable", replicas, artifact.ArtifactChecksum, artifact.SizeBytes,
            BackupArtifactEngine.Read(artifact.SourceMetadataJson), artifact.Format);
    }

    public async Task<PreparedDownload?> PrepareAsync(TenantId tenantId, Guid artifactId, Guid userId, PrepareDownloadRequest request, CancellationToken cancellationToken,
        string? filenameOverride = null, IReadOnlyDictionary<string, object?>? selectionDetails = null, int? fileCount = null,
        string? selectedPathsJson = null, string? selectedPathsSalt = null)
    {
        DownloadAuthorizationResult? auth = null;
        if (centralAuth is not null)
        {
            auth = await centralAuth.EvaluateDownloadAccessAsync(new UserId(userId), tenantId, artifactId, request.ShareId, cancellationToken);
            if (!auth.Authorized)
            {
                await store.RecordRefusalAsync(new DownloadRefusalCommand(tenantId, artifactId, userId, auth.IsPlatformAdmin ? request.ShareId : auth.AuthorizedShareId, auth.RefusalReason ?? "forbidden", time.GetUtcNow(), auth.IsPlatformAdmin), cancellationToken);
                throw new DownloadUnavailableException(auth.RefusalReason ?? "forbidden");
            }
        }
        var availability = await GetAvailabilityAsync(tenantId, artifactId, cancellationToken, reportMissing: true);
        if (availability is null) return null;
        var decrypt = request.Paths is not null ? availability.Format == BackupArtifact.BpeFormat
            : auth?.IsPlatformAdmin == true ? availability.Format == BackupArtifact.BpeFormat : request.Decrypt;
        BackupArtifact? artifact = null;
        async Task<PreparedDownload?> RefuseAsync(string reason)
        {
            await store.RecordRefusalAsync(new DownloadRefusalCommand(tenantId, artifactId, userId, auth is not null ? auth.AuthorizedShareId : request.ShareId, reason, time.GetUtcNow(), auth?.IsPlatformAdmin == true), cancellationToken);
            throw new DownloadUnavailableException(reason);
        }
        if (decrypt)
        {
            if (availability.Format != BackupArtifact.BpeFormat) return await RefuseAsync("artifact_not_encrypted");
            artifact = await store.GetArtifactAsync(tenantId, artifactId, cancellationToken);
            if (artifact is null) return null;
            if (wrapKeys is null || !await wrapKeys.OwnsKeyAsync(tenantId, artifact.EncryptionKeyId!, artifact.EncryptionKeyVersion!.Value, cancellationToken))
                return await RefuseAsync("key_unavailable");
        }
        var selected = request.ReplicaId is { } requested
            ? availability.Replicas.SingleOrDefault(replica => replica.ReplicaId == requested)
            : availability.Replicas
                .Where(replica => replica.Available)
                .OrderBy(replica => ReplicaRepairSourceEvaluator.GetProviderPriority(replica.StorageProvider))
                .FirstOrDefault();
        if (selected is null) return await RefuseAsync(request.ReplicaId is null ? availability.Reason! : "replica_not_found");
        if (!selected.Available) return await RefuseAsync(selected.Reason!);
        artifact ??= await store.GetArtifactAsync(tenantId, artifactId, cancellationToken);
        if (artifact is null) return null;
        var replica = artifact.Replicas.Single(item => item.Id == selected.ReplicaId);
        var directProvider = StorageProviderTypes.AgentTransfer(replica.StorageProvider);
        var directAgent = directProvider ? await agentSource.SelectAgentAsync(tenantId, replica, cancellationToken) : null;
        if (directProvider && directAgent is null) return await RefuseAsync("DirectPathUnavailable");
        var extension = availability.Engine switch { DatabaseEngines.PostgreSql => "dump", DatabaseEngines.MsSql => "bak", DatabaseEngines.FileSystem => "zip", _ => "bin" };
        var filename = filenameOverride ?? $"backup-{artifactId:N}.{extension}" + (availability.Format == BackupArtifact.BpeFormat && !decrypt ? ".bpe" : string.Empty);
        var session = await store.CreateAsync(new DownloadCreateCommand(tenantId, artifactId, selected.ReplicaId, userId, filename, time.GetUtcNow(), SessionLifetime,
            decrypt, directAgent, auth is not null ? auth.AuthorizedShareId : request.ShareId, selectionDetails, request.Paths is not null, selectedPathsJson, selectedPathsSalt, request.ReplicaId is null), cancellationToken);
        if (session is null) throw new DownloadUnavailableException("replica_unavailable");
        var url = $"/api/tenants/{tenantId.Value}/backup-artifacts/{artifactId}/downloads/{session.Id}/content";
        return new PreparedDownload(session.Id, url, filename, decrypt && request.Paths is null ? artifact.SourceChecksum : session.Checksum,
            session.SizeBytes, decrypt, session.AgentId is not null,
            fileCount);
    }

    public async Task<DownloadSession?> GetOwnedAsync(TenantId tenantId, Guid artifactId, Guid sessionId, Guid userId, CancellationToken cancellationToken)
    {
        var session = await store.GetAsync(tenantId, sessionId, cancellationToken);
        if (session is null || session.ArtifactId != artifactId || session.UserId != userId) return null;
        if (!session.IsTerminal && !session.IsPinned(time.GetUtcNow()))
        {
            session = await store.ExpireSessionAsync(tenantId, sessionId, time.GetUtcNow(), cancellationToken);
        }
        return session;
    }

    public Task<(Stream Stream, DownloadSession Session)> OpenReadWithFallbackAsync(DownloadSession session, CancellationToken cancellationToken, bool verifyFull = true, bool centralOnly = false) =>
        OpenReadWithFallbackCoreAsync(session, cancellationToken, verifyFull, centralOnly);

    private async Task<(Stream Stream, DownloadSession Session)> OpenReadWithFallbackCoreAsync(DownloadSession session, CancellationToken cancellationToken, bool verifyFull, bool centralOnly)
    {
        if (session.AgentId is not null || StorageProviderTypes.AgentExecuted(session.StorageProvider))
            throw new DownloadUnavailableException("DirectPathUnavailable");
        var now = time.GetUtcNow();
        if (!session.IsPinned(now)) throw new DownloadUnavailableException("download_interrupted");
        var artifact = await store.GetArtifactAsync(session.TenantId, session.ArtifactId, cancellationToken);
        if (artifact is null) throw new DownloadUnavailableException("artifact_not_found");

        bool Usable(BackupReplica replica)
        {
            var source = RestoreSource.From(artifact, replica) with { ArtifactChecksum = session.Checksum, ArtifactSizeBytes = session.SizeBytes };
            return replica.Id == session.ReplicaId
                ? replica.Status is BackupReplicaStatus.Available or BackupReplicaStatus.DeletePending
                    && SoundCopy.IsVerified(source) && SoundCopy.HasMatchingChecksum(source)
                : SoundCopy.IsSound(source, now);
        }

        var candidates = artifact.Replicas
            .Where(replica => replica.TenantId == session.TenantId && replica.ArtifactId == session.ArtifactId &&
                Usable(replica) &&
                (replica.Id == session.ReplicaId || replica.ExecutionLocation == BackupStorageExecutionLocation.Backend)
                && (!centralOnly || replica.StorageProvider == "central"))
            .OrderBy(replica => replica.Id == session.ReplicaId ? 0 : 1)
            .ThenBy(replica => ReplicaRepairSourceEvaluator.GetProviderPriority(replica.StorageProvider))
            .ThenByDescending(replica => replica.CreatedAt);

        StorageException? integrityFailure = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (candidate.Id != session.ReplicaId)
            {
                var switched = await store.SwitchReplicaAsync(session.Id, session.ReplicaId, session.LeaseOwner, candidate, cancellationToken);
                if (switched is null) continue;
                logger.LogInformation("Download {SessionId} fell back from replica {OldReplicaId} to {NewReplicaId}.",
                    session.Id, session.ReplicaId, candidate.Id);
                session = switched;
            }

            Stream? stream = null;
            try
            {
                if (candidate.ExecutionLocation == BackupStorageExecutionLocation.Agent)
                    stream = await agentSource.OpenReadAsync(session, cancellationToken);
                else
                {
                    var provider = storage.Resolve(session.TenantId, session.StorageProvider, session.StorageTarget);
                    if (provider is null || !provider.Capabilities.Supports(StorageCapabilityIds.Read)) continue;
                    stream = await provider.OpenReadAsync(new StorageObjectKey(session.Key), cancellationToken);
                }
                if (verifyFull && stream.CanSeek) await VerifyAsync(stream, session, cancellationToken);
                return (stream, session);
            }
            catch (Exception exception) when (exception is StorageException or IOException or UnauthorizedAccessException)
            {
                if (exception is StorageException { Kind: StorageFailureKind.IntegrityMismatch } mismatch) integrityFailure = mismatch;
                if (exception is StorageException { Kind: StorageFailureKind.NotFound } && missing is not null) await missing.ReportMissingAsync(session.TenantId, candidate.Id, CancellationToken.None);
                logger.LogWarning("Download read failed for replica {ReplicaId} with {ExceptionType}.", candidate.Id, exception.GetType().Name);
            }
            catch
            {
                if (stream is not null) await stream.DisposeAsync();
                throw;
            }
            if (stream is not null) await stream.DisposeAsync();
        }
        if (integrityFailure is not null) throw integrityFailure;
        throw new DownloadUnavailableException("replica_unavailable");
    }

    private static async Task VerifyAsync(Stream source, DownloadSession session, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            long length = 0;
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
                if (read == 0) break;
                length += read;
                if (length > session.SizeBytes) throw IntegrityFailure();
                hash.AppendData(buffer, 0, read);
            }
            if (length != session.SizeBytes || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), session.Checksum, StringComparison.Ordinal))
                throw IntegrityFailure();
            source.Position = 0;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static StorageException IntegrityFailure() => new(StorageFailureKind.IntegrityMismatch, "The stored backup failed integrity verification.");

    public Task ReleaseAsync(DownloadSession session, CancellationToken cancellationToken) => session.AgentId is null
        ? Task.CompletedTask : agentSource.ReleaseAsync(session.Id, cancellationToken);

    private async Task<string?> GetReasonAsync(BackupArtifact artifact, BackupReplica replica, bool reportMissing, CancellationToken cancellationToken)
    {
        if (replica.TenantId != artifact.TenantId || replica.ArtifactId != artifact.Id ||
            !SoundCopy.IsSound(RestoreSource.From(artifact, replica), time.GetUtcNow())) return "replica_unavailable";
        if (replica.ExecutionLocation == BackupStorageExecutionLocation.Agent || StorageProviderTypes.AgentTransfer(replica.StorageProvider))
            return await agentSource.GetUnavailableReasonAsync(artifact.TenantId, replica, cancellationToken);
        var provider = storage.Resolve(artifact.TenantId, replica.StorageProvider, replica.StorageTarget);
        if (provider is null) return "storage_not_configured";
        if (!provider.Capabilities.Supports(StorageCapabilityIds.Read)) return "storage_read_not_supported";
        try
        {
            if (await provider.ExistsAsync(new StorageObjectKey(replica.Key), cancellationToken)) return null;
            if (reportMissing && missing is not null) await missing.ReportMissingAsync(artifact.TenantId, replica.Id, cancellationToken);
            return "replica_unavailable";
        }
        catch (StorageException exception)
        {
            logger.LogWarning("Download availability failed with {FailureKind} for artifact {ArtifactId}, replica {ReplicaId}", exception.Kind, artifact.Id, replica.Id);
            return "replica_unavailable";
        }
    }
}

