using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Backups;

public sealed class CentralUploadRecoveryWorker(
    DbContextOptions<PlatformDbContext> options, IBackupStorageResolver storages, TimeProvider time,
    ILogger<CentralUploadRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        try
        {
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { logger.LogError(exception, "Central upload recovery failed."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scan = PlatformOperationsDbContext.Create(options);
        var now = time.GetUtcNow();
        var ids = await scan.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM central_upload_sessions
            WHERE "State" IN ('Open', 'Publishing') AND "LeaseUntil" <= {now}
            ORDER BY "LeaseUntil" LIMIT 100
            """).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            try { await RecoverAsync(id, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Unable to recover central upload {SessionId}.", id); }
        }
    }

    private async Task RecoverAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = PlatformOperationsDbContext.Create(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow();
        var rows = await db.Database.SqlQuery<Session>($"""
            SELECT "TenantId", "State", "TemporaryKey", "FinalKey", "BytesWritten"
            FROM central_upload_sessions WHERE "Id" = {id} AND "State" IN ('Open', 'Publishing')
              AND "LeaseUntil" <= {now} FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);
        if (rows.Count == 0) return;
        var session = rows[0];
        var storage = storages.Resolve(new TenantId(session.TenantId), "central", "central")
            ?? throw new InvalidOperationException("Central storage is unavailable for recovery.");
        var temporary = new StorageObjectKey(session.TemporaryKey);
        var final = new StorageObjectKey(session.FinalKey);
        string state;
        string? checksum = null;
        long? size = null;
        if (session.State == "Publishing")
        {
            var metadata = await storage.GetMetadataAsync(final, cancellationToken);
            if (metadata is { SizeBytes: > 0 } && metadata.SizeBytes == session.BytesWritten)
            {
                await using var stream = await storage.OpenReadAsync(final, cancellationToken);
                checksum = (await ContentHasher.ComputeSha256Async(stream, null, cancellationToken)).Hex;
                size = metadata.SizeBytes;
                state = "Published";
            }
            else
            {
                if (metadata is not null) await storage.DeleteAsync(final, cancellationToken);
                state = "Aborted";
            }
        }
        else state = "Expired";
        await storage.DeleteAsync(temporary, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "State" = {state}, "Checksum" = {checksum}, "SizeBytes" = {size}, "UpdatedAt" = {now}
            WHERE "Id" = {id}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private sealed class Session
    {
        public Guid TenantId { get; init; }
        public required string State { get; init; }
        public required string TemporaryKey { get; init; }
        public required string FinalKey { get; init; }
        public long BytesWritten { get; init; }
    }
}
