using System.Buffers;
using System.Security.Cryptography;
using BackupPlatform.Api.Downloads;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Downloads;
using BackupPlatform.Application.Storage;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Encryption;
using BackupPlatform.Domain.Downloads;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.Net.Http.Headers;
namespace BackupPlatform.Api.Downloads;

public sealed class DownloadStreamer(IDownloadStore store, DownloadService service, TimeProvider time, ILogger<DownloadStreamer> logger, AgentDownloadSpool spool,
    ITenantWrapKeyStore? keys = null, ActiveDownloadRegistry? registry = null, BackupSelectionRegistry? selections = null, IWorkspaceOperationGate? gate = null, BackupArchiveIndexService? indexService = null)
{
    private const int BufferSize = 64 * 1024;

    public async Task StreamAsync(HttpContext context, DownloadSession session)
    {
        var owner = Guid.NewGuid().ToString("D");
        var releaseSession = session;
        using var revocationCts = new CancellationTokenSource();
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, revocationCts.Token);
        using var registration = registry?.Register(session.Id, session.ShareId, revocationCts);
        StoredBackupSelection? selected = null;
        selections?.TryGet(session.Id, out selected);
        DownloadSession? claimed;
        try
        {
            claimed = await store.TransitionAsync(session.Id, new DownloadTransition(DownloadState.Ready, DownloadState.Streaming, null, owner,
                time.GetUtcNow(), DownloadService.LeaseDuration), context.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Download {SessionId} stream authorization audit failed with {ExceptionType}; no bytes transferred", session.Id, exception.GetType().Name);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { error = "download_unavailable" }, context.RequestAborted);
            return;
        }
        if (claimed is null)
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(new { error = "download_unavailable" }, context.RequestAborted);
            return;
        }
        long selectionSent = 0;
        long transferred = 0;
        IWorkspaceOperationLease? workspaceLease = null;
        using var renewStop = new CancellationTokenSource();
        var renewal = RenewAsync(session.Id, owner, () => Interlocked.Read(ref transferred), transfer, renewStop.Token);
        var buffer = selected is null ? ArrayPool<byte>.Shared.Rent(BufferSize) : [];
        var streamEntered = false;
        var readyForRetry = false;
        try
        {
            transfer.Token.ThrowIfCancellationRequested();
            if (selected is null && claimed.IsSelection)
                throw new DownloadUnavailableException("selection_unavailable");
            if (selected is not null)
            {
                streamEntered = selections!.TryEnterStream(session.UserId, session.TenantId);
                if (!streamEntered) throw new DownloadUnavailableException("too_many_downloads");
            }
            if (selected is not null && gate is not null)
            {
                workspaceLease = await gate.TryEnterAsync(session.TenantId, transfer.Token).ConfigureAwait(false);
                if (workspaceLease is null) throw new DownloadUnavailableException("storage_moving");
            }
            var (source, activeSession) = selected is not null
                ? await service.OpenReadWithFallbackAsync(claimed, transfer.Token, verifyFull: false, centralOnly: true).ConfigureAwait(false)
                : await service.OpenReadWithFallbackAsync(claimed, transfer.Token).ConfigureAwait(false);
            await using (source)
            {
                session = activeSession;
                context.Response.ContentType = "application/octet-stream";
                if (selected is null && !session.Decrypted) context.Response.ContentLength = session.SizeBytes;
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
                {
                    FileName = selected?.Filename ?? session.Filename,
                    FileNameStar = selected?.DisplayName ?? session.Filename
                }.ToString();
                if (selected is not null)
                {
                    await StreamSelectionAsync(context, session, selected, source,
                        bytes =>
                        {
                            var sent = Interlocked.Add(ref selectionSent, bytes);
                            Interlocked.Exchange(ref transferred, Math.Min(session.SizeBytes, sent));
                        }, transfer.Token).ConfigureAwait(false);
                }
                else if (session.Decrypted)
                {
                    await DecryptToResponseAsync(context, session, source, buffer, bytesWritten =>
                    {
                        var next = Math.Min(session.SizeBytes, Interlocked.Read(ref transferred) + bytesWritten);
                        Interlocked.Exchange(ref transferred, next);
                    }, transfer.Token);
                    Interlocked.Exchange(ref transferred, session.SizeBytes);
                }
                else
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long readBytes = 0;
                    while (readBytes < session.SizeBytes)
                    {
                        var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(BufferSize, session.SizeBytes - readBytes)), transfer.Token);
                        if (read == 0) throw IntegrityFailure();
                        hash.AppendData(buffer, 0, read);
                        readBytes += read;
                        var writeLength = readBytes == session.SizeBytes ? read - 1 : read;
                        if (writeLength > 0)
                        {
                            await context.Response.Body.WriteAsync(buffer.AsMemory(0, writeLength), transfer.Token);
                            Interlocked.Add(ref transferred, writeLength);
                        }
                        if (readBytes == session.SizeBytes) buffer[0] = buffer[read - 1];
                    }

                    if (await source.ReadAsync(buffer.AsMemory(1, 1), transfer.Token) != 0 ||
                        !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), session.Checksum, StringComparison.Ordinal)) throw IntegrityFailure();
                    await context.Response.Body.WriteAsync(buffer.AsMemory(0, 1), transfer.Token);
                    Interlocked.Increment(ref transferred);
                }
                await context.Response.Body.FlushAsync(transfer.Token);
                await StopRenewalAsync(renewStop, renewal);
                var completed = await store.TransitionAsync(session.Id, new DownloadTransition(DownloadState.Streaming, DownloadState.Completed, owner, null,
                    time.GetUtcNow(), Bytes: transferred, SentBytes: selected is not null ? selectionSent : (long?)null), transfer.Token);
                if (completed is null) throw new DownloadUnavailableException("download_interrupted");
            }
        }
        catch (Exception exception)
        {
            await StopRenewalAsync(renewStop, renewal);
            var revoked = revocationCts.IsCancellationRequested
                || (session.ShareId is { } sid && await SafeIsShareRevokedAsync(session, sid));
            var cancelled = revoked || context.RequestAborted.IsCancellationRequested;
            var code = revoked ? "cancelled_by_revocation" : cancelled ? "download_cancelled" : exception switch
            {
                DownloadUnavailableException unavailable => unavailable.Code,
                BackupArchiveException archive => archive.Code,
                BpeFormatException => "integrity_mismatch",
                TenantWrapKeyUnavailableException => "key_unavailable",
                StorageException { Kind: StorageFailureKind.IntegrityMismatch } => "integrity_mismatch",
                StorageException { Kind: StorageFailureKind.NotFound } => "replica_unavailable",
                FileNotFoundException or DirectoryNotFoundException => "replica_unavailable",
                _ when transfer.IsCancellationRequested => "download_interrupted",
                _ => "transfer_failed"
            };
            logger.LogWarning("Download {SessionId} ended with {FailureCode} ({ExceptionType}) after {Bytes} bytes", session.Id, code, exception.GetType().Name, transferred);
            try
            {
                var retry = selected is not null && code == "try_again_later" && !context.Response.HasStarted && selectionSent == 0;
                if (retry && streamEntered)
                {
                    selections!.ReleaseStream(session.UserId, session.TenantId);
                    streamEntered = false;
                }
                var state = retry ? DownloadState.Ready : cancelled ? DownloadState.Cancelled : DownloadState.Failed;
                var updated = await store.TransitionAsync(session.Id, new DownloadTransition(DownloadState.Streaming, state,
                    owner, null, time.GetUtcNow(), Bytes: transferred, FailureCode: code, SentBytes: selected is not null ? selectionSent : (long?)null), CancellationToken.None);
                readyForRetry = retry && updated is not null;
            }
            catch (Exception auditException)
            {
                logger.LogError("Download {SessionId} terminal audit failed with {ExceptionType}; expiring durable hold remains authoritative", session.Id, auditException.GetType().Name);
            }
            if (context.Response.HasStarted || transferred > 0) context.Abort();
            else
            {
                context.Response.Headers.Clear();
                context.Response.StatusCode = code == "too_many_downloads" ? StatusCodes.Status429TooManyRequests : StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(new { error = code }, CancellationToken.None);
            }
        }
        finally
        {
            renewStop.Cancel();
            if (streamEntered) selections?.ReleaseStream(session.UserId, session.TenantId);
            if (!readyForRetry) selections?.Remove(session.Id);
            if (buffer.Length != 0) ArrayPool<byte>.Shared.Return(buffer);
            if (workspaceLease is not null) await workspaceLease.DisposeAsync().ConfigureAwait(false);
            try { await service.ReleaseAsync(releaseSession, CancellationToken.None); }
            catch (Exception exception) { logger.LogError("Download {SessionId} temporary stream cleanup failed with {ExceptionType}", session.Id, exception.GetType().Name); }
        }
    }

    private async Task StreamSelectionAsync(HttpContext context, DownloadSession session, StoredBackupSelection selection, Stream source,
        Action<int> onBytesWritten, CancellationToken cancellationToken)
    {
        var artifact = await store.GetArtifactAsync(session.TenantId, session.ArtifactId, cancellationToken) ?? throw new DownloadUnavailableException("artifact_not_found");
        Func<IReadOnlyList<BpeRecipientEntry>, CancellationToken, Task<byte[]>>? unwrapDek = null;
        if (session.Decrypted)
        {
            if (artifact is not { Format: BackupArtifact.BpeFormat, EncryptionKeyId: { } keyId, EncryptionWrappedDekBase64: { } wrapped })
                throw new DownloadUnavailableException("artifact_not_encrypted");
            var tenantWrapKeys = keys ?? throw new TenantWrapKeyUnavailableException();
            unwrapDek = (_, token) => tenantWrapKeys.UnwrapDekAsync(session.TenantId, "download", session.Id, keyId, Convert.FromBase64String(wrapped), token);
        }
        var replica = artifact.Replicas.SingleOrDefault(item => item.Id == session.ReplicaId) ?? throw new DownloadUnavailableException("replica_unavailable");
        var resolved = await ResolveSelectionAsync(session, selection, artifact, replica, cancellationToken).ConfigureAwait(false);
        if (BackupSelectionStreamer.IsSingleFile(resolved)) context.Response.ContentLength = resolved.TotalSizeBytes;
        await using var plain = await BackupArchive.OpenPlainAsync(source, session.Decrypted, unwrapDek, cancellationToken).ConfigureAwait(false);
        var progress = new ProgressWriteStream(context.Response.Body, onBytesWritten);
        await BackupSelectionStreamer.WriteAsync(progress, plain, resolved, cancellationToken).ConfigureAwait(false);
        await context.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<BackupSelection> ResolveSelectionAsync(DownloadSession session, StoredBackupSelection selection,
        BackupArtifact artifact, BackupReplica replica, CancellationToken cancellationToken)
    {
        var index = await (indexService ?? throw new DownloadUnavailableException("download_unavailable"))
            .GetOrLoadAsync(session.TenantId, artifact, replica, session.Decrypted, cancellationToken).ConfigureAwait(false);
        return index.Resolve(selection.Paths, selection.DisplayName);
    }

    private sealed class ProgressWriteStream(Stream inner, Action<int> onBytesWritten) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            onBytesWritten(count);
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            onBytesWritten(buffer.Length);
        }
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            onBytesWritten(count);
        }
    }

    private async Task DecryptToResponseAsync(HttpContext context, DownloadSession session, Stream source, byte[] buffer, Action<int> onBytesWritten, CancellationToken cancellationToken)
    {
        var artifact = await store.GetArtifactAsync(session.TenantId, session.ArtifactId, cancellationToken) ?? throw new DownloadUnavailableException("artifact_not_found");
        if (artifact is not { Format: BackupArtifact.BpeFormat, EncryptionKeyId: { } keyId, EncryptionWrappedDekBase64: { } wrapped }) throw new DownloadUnavailableException("artifact_not_encrypted");
        await using var ciphertext = spool.CreateFile();
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            long length = 0;
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken);
                if (read == 0) break;
                length += read;
                if (length > session.SizeBytes) throw IntegrityFailure();
                hash.AppendData(buffer, 0, read);
                await ciphertext.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            if (length != session.SizeBytes || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), session.Checksum, StringComparison.Ordinal))
                throw IntegrityFailure();
        }
        ciphertext.Position = 0;
        await using var plaintext = spool.CreateFile();
        await BpeDecryptor.DecryptAsync(ciphertext, plaintext,
            (_, token) => (keys ?? throw new TenantWrapKeyUnavailableException()).UnwrapDekAsync(session.TenantId, "download", session.Id, keyId, Convert.FromBase64String(wrapped), token), cancellationToken);
        plaintext.Position = 0;
        var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(plaintext, cancellationToken));
        if (!string.Equals(checksum, artifact.SourceChecksum, StringComparison.Ordinal)) throw IntegrityFailure();
        plaintext.Position = 0;
        if (await store.TransitionAsync(session.Id, new DownloadTransition(DownloadState.Streaming, DownloadState.Streaming, session.LeaseOwner, session.LeaseOwner,
            time.GetUtcNow(), DownloadService.LeaseDuration), cancellationToken) is null) throw new DownloadUnavailableException("download_interrupted");
        int plaintextRead;
        while ((plaintextRead = await plaintext.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken)) > 0)
        {
            await context.Response.Body.WriteAsync(buffer.AsMemory(0, plaintextRead), cancellationToken);
            onBytesWritten(plaintextRead);
        }
    }

    private async Task<bool> SafeIsShareRevokedAsync(DownloadSession session, Guid shareId)
    {
        try
        {
            return await store.IsShareRevokedAsync(session.TenantId, shareId, CancellationToken.None);
        }
        catch
        {
            return false;
        }
    }

    private async Task RenewAsync(Guid sessionId, string owner, Func<long> transferred, CancellationTokenSource transfer, CancellationToken stop)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), time);
            while (await timer.WaitForNextTickAsync(stop))
            {
                var renewed = await store.TransitionAsync(sessionId, new DownloadTransition(DownloadState.Streaming, DownloadState.Streaming, owner, owner,
                    time.GetUtcNow(), DownloadService.LeaseDuration, transferred()), stop);
                if (renewed is not null) continue;
                transfer.Cancel();
                return;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError("Download {SessionId} lease renewal failed with {ExceptionType}", sessionId, exception.GetType().Name);
            transfer.Cancel();
        }
    }

    private static async Task StopRenewalAsync(CancellationTokenSource stop, Task renewal)
    {
        stop.Cancel();
        await renewal;
    }

    private static StorageException IntegrityFailure() => new(StorageFailureKind.IntegrityMismatch, "The stored backup failed integrity verification.");
}
