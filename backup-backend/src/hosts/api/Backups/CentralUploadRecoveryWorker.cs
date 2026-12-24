using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.ManagedService;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.StorageProviders.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Api.Backups;

public sealed class CentralUploadRecoveryWorker(
    DbContextOptions<PlatformDbContext> options, IBackupStorageResolver storages, TimeProvider time,
    ILogger<CentralUploadRecoveryWorker> logger, BackupRetentionOptions? retention = null) : BackgroundService
{
    private readonly BackupRetentionOptions _retention = retention ?? new BackupRetentionOptions();
    private readonly CentralUploadSessionStore _sessions = new(options);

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
        var abandonedBefore = now - _retention.PartialUploadMinimumAge;
        var ids = await scan.Database.SqlQuery<Guid>($"""
            SELECT s."Id" AS "Value" FROM central_upload_sessions s
            WHERE s."LeaseUntil" <= {now}
              AND (s."State" = 'Publishing'
                   OR (s."State" = 'Open'
                       AND (s."UpdatedAt" <= {abandonedBefore}
                            OR EXISTS (SELECT 1 FROM backup_runs r
                                       WHERE r."Id" = s."ReservationId" AND r."TenantId" = s."TenantId"
                                         AND (r."Status" IN (4, 5, 6, 7) OR r."CancellationRequestedAt" IS NOT NULL)))))
            ORDER BY s."LeaseUntil" LIMIT 100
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
        var now = time.GetUtcNow();
        var abandonedBefore = now - _retention.PartialUploadMinimumAge;
        Session? session;
        await using (var db = PlatformOperationsDbContext.Create(options))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var rows = await db.Database.SqlQuery<Session>($"""
                SELECT s."TenantId", s."AttemptId", s."ReservationId", s."State", s."TemporaryKey", s."FinalKey", s."BytesWritten", s."UpdatedAt"
                FROM central_upload_sessions s
                WHERE s."Id" = {id} AND s."LeaseUntil" <= {now}
                  AND (s."State" = 'Publishing'
                       OR (s."State" = 'Open'
                           AND (s."UpdatedAt" <= {abandonedBefore}
                                OR EXISTS (SELECT 1 FROM backup_runs r
                                           WHERE r."Id" = s."ReservationId" AND r."TenantId" = s."TenantId"
                                             AND (r."Status" IN (4, 5, 6, 7) OR r."CancellationRequestedAt" IS NOT NULL)))))
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(cancellationToken);
            if (rows.Count == 0) return;
            session = rows[0];
            var storage = storages.Resolve(new TenantId(session.TenantId), "central", "central")
                ?? throw new InvalidOperationException("Central storage is unavailable for recovery.");
            StorageObjectKey.TryCreate(session.TemporaryKey, out var temporary);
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
            if (temporary is not null)
            {
                await storage.DeleteAsync(temporary, cancellationToken);
                if (await storage.ExistsAsync(temporary, cancellationToken))
                    throw new InvalidOperationException("Temporary central upload remains after deletion.");
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE central_upload_sessions SET "State" = {state}, "Checksum" = {checksum}, "SizeBytes" = {size}, "UpdatedAt" = {now}
                WHERE "Id" = {id}
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        await _sessions.ReleaseAfterRecoveryAsync(session.TenantId, session.ReservationId, session.AttemptId, session.State == "Open", now, cancellationToken);
    }

    private sealed class Session
    {
        public Guid TenantId { get; init; }
        public Guid AttemptId { get; init; }
        public Guid ReservationId { get; init; }
        public required string State { get; init; }
        public required string TemporaryKey { get; init; }
        public required string FinalKey { get; init; }
        public long BytesWritten { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }
    }
}
