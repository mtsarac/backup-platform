using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Quota;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.ManagedService;

public enum CentralUploadOpen { Opened, Refused, QuotaExceeded, Busy, OffsetMismatch, AlreadyPublished }

public sealed record CentralUploadTicket(
    CentralUploadOpen Outcome,
    Guid SessionId = default,
    string? TemporaryKey = null,
    CentralUploadResponse? Published = null,
    string? StaleTemporaryKey = null);

public sealed class CentralUploadSessionStore(DbContextOptions<PlatformDbContext> options)
{
    public async Task<CentralUploadTicket> GetStatusAsync(BackupLeaseCommand command, string finalKey, TimeSpan partialMaxAge, CancellationToken cancellationToken)
    {
        var refused = new CentralUploadTicket(CentralUploadOpen.Refused);
        if (partialMaxAge <= TimeSpan.Zero || !ManagedBackupLayout.TryParseStorageKey(finalKey, out var final) || final is null || final.IsPartial)
            return refused;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken)) return refused;
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId
            && run.Attempts.Any(attempt => attempt.Id == command.AttemptId), cancellationToken);
        if (run is null || run.CurrentAttempt.Id != command.AttemptId || run.CurrentAttempt.Status != BackupStatus.Running
            || !run.CurrentAttempt.HasLease(command.LeaseToken, command.Now)
            || final.TenantId != command.TenantId.Value || final.JobId != run.JobId || final.RunId != run.Id || final.AttemptId != command.AttemptId
            || !run.Configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Central)) return refused;
        var published = await context.Database.SqlQuery<PublishedRow>($"""
            SELECT "FinalKey", "SizeBytes", "Checksum" FROM central_upload_sessions
            WHERE "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId} AND "State" = 'Published' LIMIT 1
            """).ToListAsync(cancellationToken);
        if (published.Count > 0)
        {
            var done = published[0];
            return done.FinalKey == finalKey
                ? new(CentralUploadOpen.AlreadyPublished, Published: new(done.FinalKey, done.SizeBytes, done.Checksum))
                : refused;
        }
        var active = await context.Database.SqlQuery<ActiveRow>($"""
            SELECT "Id", "AttemptId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "UpdatedAt"
            FROM central_upload_sessions
            WHERE "TenantId" = {command.TenantId.Value} AND "ReservationId" = {run.Id} AND "State" IN ('Open', 'Publishing')
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (active.Count == 0) return new(CentralUploadOpen.Opened);
        var current = active[0];
        if (current.State == "Publishing" || current.LeaseUntil > command.Now) return new(CentralUploadOpen.Busy);
        if (current.AttemptId != command.AttemptId || command.Now - current.UpdatedAt >= partialMaxAge)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE central_upload_sessions SET "State" = 'Expired', "UpdatedAt" = {command.Now}
                WHERE "Id" = {current.Id} AND "TenantId" = {command.TenantId.Value}
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(CentralUploadOpen.Opened, StaleTemporaryKey: current.TemporaryKey);
        }
        if (current.FinalKey != finalKey) return refused;
        return new(CentralUploadOpen.Opened, current.Id, current.TemporaryKey);
    }

    public async Task<CentralUploadTicket> OpenOrResumeAsync(BackupLeaseCommand command, string finalKey, long totalSizeBytes, long offsetBytes,
        TimeSpan leaseDuration, TimeSpan partialMaxAge, CancellationToken cancellationToken)
    {
        var refused = new CentralUploadTicket(CentralUploadOpen.Refused);
        if (totalSizeBytes <= 0 || offsetBytes < 0 || offsetBytes >= totalSizeBytes || leaseDuration <= TimeSpan.Zero || partialMaxAge <= TimeSpan.Zero
            || !ManagedBackupLayout.TryParseStorageKey(finalKey, out var final) || final is null || final.IsPartial) return refused;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken)) return refused;
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId
            && run.Attempts.Any(attempt => attempt.Id == command.AttemptId), cancellationToken);
        if (run is null || run.CurrentAttempt.Id != command.AttemptId || run.CurrentAttempt.Status != BackupStatus.Running
            || !run.CurrentAttempt.HasLease(command.LeaseToken, command.Now)
            || final.TenantId != command.TenantId.Value || final.JobId != run.JobId || final.RunId != run.Id || final.AttemptId != command.AttemptId
            || !run.Configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Central)) return refused;
        var published = await context.Database.SqlQuery<PublishedRow>($"""
            SELECT "FinalKey", "SizeBytes", "Checksum" FROM central_upload_sessions
            WHERE "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId} AND "State" = 'Published' LIMIT 1
            """).ToListAsync(cancellationToken);
        if (published.Count > 0)
        {
            var done = published[0];
            return done.FinalKey == finalKey && done.SizeBytes == totalSizeBytes
                ? new(CentralUploadOpen.AlreadyPublished, Published: new(done.FinalKey, done.SizeBytes, done.Checksum))
                : refused;
        }
        if (!await TenantUsageEngine.LockTenantAsync(context, command.TenantId, cancellationToken)) return refused;
        if (await TenantUsageEngine.ReleaseStaleReservationsAsync(context, command.TenantId, command.Now, cancellationToken) > 0)
            await TenantUsageEngine.RefreshReservedAsync(context, command.TenantId, cancellationToken);
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, command.TenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, command.TenantId, command.Now, cancellationToken);
        if (!policy.IncludedStorageScopes.IncludesEverything || entitlement.DenialCode(EntitlementOperation.StartNewBackupRun) is not null
            || entitlement.StorageLimit is null) return refused;
        if (entitlement.StorageLimit.Value.IsUnlimited)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt", "TrackingOnly")
                VALUES ({run.Id}, {command.TenantId.Value}, {totalSizeBytes}, {command.Now}, {command.Now.Add(leaseDuration)}, TRUE)
                ON CONFLICT ("RunId") DO NOTHING
                """, cancellationToken);
        }
        else
        {
            if (await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id
                && row.TenantId == command.TenantId && EF.Property<bool>(row, "TrackingOnly"), cancellationToken)) return refused;
            if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups) return refused;
            if (!await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.TenantId == command.TenantId && row.RunId == run.Id, cancellationToken))
            {
                var measured = await PostgreSqlBackupAdmissionPolicy.DecideMeasuredSizeAsync(context, command.TenantId, run, totalSizeBytes, command.Now, cancellationToken);
                if (measured == MeasuredOutcome.Denied) return new(CentralUploadOpen.QuotaExceeded);
                if (measured != MeasuredOutcome.Reserved) return refused;
            }
            else
            {
                var (granted, _) = await PostgreSqlBackupAdmissionPolicy.AdjustQuotaReservationAsync(context, command.TenantId, run,
                    command.AttemptId, totalSizeBytes, command.Now, cancellationToken);
                if (!granted) return new(CentralUploadOpen.QuotaExceeded);
            }
        }
        var reservation = await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id
            && row.TenantId == command.TenantId && row.ReleasedAt == null, cancellationToken);
        if (!reservation) return refused;
        string? staleTemporaryKey = null;
        var active = await context.Database.SqlQuery<ActiveRow>($"""
            SELECT "Id", "AttemptId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "UpdatedAt"
            FROM central_upload_sessions
            WHERE "TenantId" = {command.TenantId.Value} AND "ReservationId" = {run.Id} AND "State" IN ('Open', 'Publishing')
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (active.Count > 0)
        {
            var current = active[0];
            if (current.State == "Publishing" || current.LeaseUntil > command.Now) return new(CentralUploadOpen.Busy);
            if (current.AttemptId != command.AttemptId || command.Now - current.UpdatedAt >= partialMaxAge)
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE central_upload_sessions SET "State" = 'Expired', "UpdatedAt" = {command.Now}
                    WHERE "Id" = {current.Id} AND "TenantId" = {command.TenantId.Value}
                    """, cancellationToken);
                staleTemporaryKey = current.TemporaryKey;
                if (offsetBytes > 0)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return new(CentralUploadOpen.OffsetMismatch, StaleTemporaryKey: staleTemporaryKey);
                }
            }
            else
            {
                if (current.FinalKey != finalKey) return refused;
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE central_upload_sessions
                    SET "BytesWritten" = LEAST("BytesWritten", {offsetBytes}), "LeaseUntil" = {command.Now.Add(leaseDuration)}, "UpdatedAt" = {command.Now}
                    WHERE "Id" = {current.Id} AND "TenantId" = {command.TenantId.Value} AND "State" = 'Open'
                    """, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new(CentralUploadOpen.Opened, current.Id, current.TemporaryKey);
            }
        }
        if (offsetBytes > 0) return new(CentralUploadOpen.OffsetMismatch);
        var sessionId = Guid.NewGuid();
        var temporaryKey = finalKey[..^final.FileName.Length] + "." + final.FileName + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES ({sessionId}, {command.TenantId.Value}, {command.AttemptId}, {run.Id}, 'Open', {temporaryKey}, {finalKey}, {command.Now.Add(leaseDuration)}, {command.Now}, {command.Now})
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(CentralUploadOpen.Opened, sessionId, temporaryKey, StaleTemporaryKey: staleTemporaryKey);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new(CentralUploadOpen.Busy);
        }
    }

    public async Task<CentralUploadOpen> TryOpenAsync(BackupLeaseCommand command, Guid sessionId, string temporaryKey, string finalKey,
        long sizeBytes, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        const CentralUploadOpen refused = CentralUploadOpen.Refused;
        if (sessionId == Guid.Empty || sizeBytes <= 0 || leaseDuration <= TimeSpan.Zero
            || !ManagedBackupLayout.TryParseStorageKey(finalKey, out var final) || final is null || final.IsPartial
            || !ManagedBackupLayout.TryParseStorageKey(temporaryKey, out var temporary) || temporary is null || !temporary.IsPartial
            || !ManagedBackupLayout.IsPartialSibling(finalKey, temporaryKey)) return refused;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken)) return refused;
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId
            && run.Attempts.Any(attempt => attempt.Id == command.AttemptId), cancellationToken);
        if (run is null || run.CurrentAttempt.Id != command.AttemptId || run.CurrentAttempt.Status != BackupStatus.Running
            || !run.CurrentAttempt.HasLease(command.LeaseToken, command.Now)
            || final.TenantId != command.TenantId.Value || final.JobId != run.JobId || final.RunId != run.Id || final.AttemptId != command.AttemptId
            || !run.Configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Central)) return refused;
        var published = await context.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM central_upload_sessions
            WHERE "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId} AND "State" = 'Published' LIMIT 1
            """).AnyAsync(cancellationToken);
        if (published) return refused;
        if (!await TenantUsageEngine.LockTenantAsync(context, command.TenantId, cancellationToken)) return refused;
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, command.TenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, command.TenantId, command.Now, cancellationToken);
        if (!policy.IncludedStorageScopes.IncludesEverything || entitlement.DenialCode(EntitlementOperation.StartNewBackupRun) is not null
            || entitlement.StorageLimit is null) return refused;
        if (entitlement.StorageLimit.Value.IsUnlimited)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO quota_reservations ("RunId", "TenantId", "Bytes", "CreatedAt", "ExpiresAt", "TrackingOnly")
                VALUES ({run.Id}, {command.TenantId.Value}, {sizeBytes}, {command.Now}, {command.Now.Add(leaseDuration)}, TRUE)
                ON CONFLICT ("RunId") DO NOTHING
                """, cancellationToken);
        }
        else
        {
            if (await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id
                && row.TenantId == command.TenantId && EF.Property<bool>(row, "TrackingOnly"), cancellationToken)) return refused;
            if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups) return refused;
            var (granted, _) = await PostgreSqlBackupAdmissionPolicy.AdjustQuotaReservationAsync(context, command.TenantId, run,
                command.AttemptId, sizeBytes, command.Now, cancellationToken);
            if (!granted) return CentralUploadOpen.QuotaExceeded;
        }
        var reservation = await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id
            && row.TenantId == command.TenantId && row.ReleasedAt == null, cancellationToken);
        if (!reservation) return refused;
        try
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES ({sessionId}, {command.TenantId.Value}, {command.AttemptId}, {run.Id}, 'Open', {temporaryKey}, {finalKey}, {command.Now.Add(leaseDuration)}, {command.Now}, {command.Now})
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CentralUploadOpen.Opened;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation) { return CentralUploadOpen.Busy; }
    }

    public async Task<bool> ExtendAsync(BackupLeaseCommand command, Guid sessionId, long bytesWritten, TimeSpan leaseDuration, CancellationToken cancellationToken, bool publishing = false)
    {
        if (sessionId == Guid.Empty || bytesWritten < 0 || leaseDuration <= TimeSpan.Zero) return false;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken)) return false;
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId
            && run.AgentId == command.AgentId && run.Attempts.Any(attempt => attempt.Id == command.AttemptId), cancellationToken);
        if (run is null || run.CurrentAttempt.Id != command.AttemptId || run.CurrentAttempt.Status != BackupStatus.Running
            || !run.CurrentAttempt.HasLease(command.LeaseToken, command.Now)) return false;
        if (!await TenantUsageEngine.LockTenantAsync(context, command.TenantId, cancellationToken)) return false;
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, command.TenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, command.TenantId, command.Now, cancellationToken);
        if (!policy.IncludedStorageScopes.IncludesEverything || entitlement.DenialCode(EntitlementOperation.StartNewBackupRun) is not null
            || entitlement.StorageLimit is null) return false;
        if (!entitlement.StorageLimit.Value.IsUnlimited && (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups
            || await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id
                && row.TenantId == command.TenantId && EF.Property<bool>(row, "TrackingOnly"), cancellationToken))) return false;
        var maximum = await TenantUsageEngine.ReadRunMaxArtifactBytesAsync(context, run, command.Now, cancellationToken);
        if (maximum is { } limit && bytesWritten > limit) return false;
        var state = publishing ? "Publishing" : "Open";
        var changed = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "State" = {state}, "BytesWritten" = {bytesWritten}, "LeaseUntil" = GREATEST("LeaseUntil", {command.Now.Add(leaseDuration)}), "UpdatedAt" = {command.Now}
            WHERE "Id" = {sessionId} AND "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId}
              AND "State" = 'Open' AND "LeaseUntil" > {command.Now} AND "BytesWritten" <= {bytesWritten}
            """, cancellationToken);
        if (changed != 1) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Records the server-computed evidence. Idempotent: true when the session is Published with exactly this evidence.</summary>
    public async Task<bool> PublishAsync(Guid tenantId, Guid sessionId, long sizeBytes, string checksum, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "State" = 'Published', "SizeBytes" = {sizeBytes}, "Checksum" = {checksum}, "UpdatedAt" = {now}
            WHERE "Id" = {sessionId} AND "TenantId" = {tenantId} AND "State" = 'Publishing'
            """, cancellationToken);
        return await context.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM central_upload_sessions
            WHERE "Id" = {sessionId} AND "TenantId" = {tenantId} AND "State" = 'Published' AND "SizeBytes" = {sizeBytes} AND "Checksum" = {checksum}
            """).AnyAsync(cancellationToken);
    }

    /// <summary>Ends an Open or Publishing session whose object was not published. Idempotent; the reservation is then released by the normal paths.</summary>
    public async Task AbortAsync(Guid tenantId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "State" = 'Aborted', "UpdatedAt" = {now}
            WHERE "Id" = {sessionId} AND "TenantId" = {tenantId} AND "State" IN ('Open', 'Publishing')
            """, cancellationToken);
    }

    public async Task SuspendAsync(Guid tenantId, Guid sessionId, long bytesWritten, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var clamped = Math.Max(0, bytesWritten);
        await using var context = PlatformOperationsDbContext.Create(options);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "BytesWritten" = {clamped}, "LeaseUntil" = {now}, "UpdatedAt" = {now}
            WHERE "Id" = {sessionId} AND "TenantId" = {tenantId} AND "State" = 'Open'
            """, cancellationToken);
    }

    public async Task ReleaseAfterRecoveryAsync(Guid tenantGuid, Guid runId, Guid attemptId, bool abandonRun, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = new TenantId(tenantGuid);
        await using var context = PlatformOperationsDbContext.Create(options);
        var owner = await context.BackupRuns.AsNoTracking()
            .Where(run => run.TenantId == tenantId && run.Id == runId)
            .Select(run => run.AgentId)
            .SingleOrDefaultAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (abandonRun && owner is not null && await BackupRunQueries.LockAgentAsync(context, tenantId, owner, cancellationToken))
        {
            var run = await BackupRunQueries.Runs(context)
                .SingleOrDefaultAsync(item => item.TenantId == tenantId && item.Id == runId && item.AgentId == owner, cancellationToken);
            if (run is not null && !run.IsTerminal && run.CurrentAttempt.Id == attemptId)
            {
                var wasTerminal = run.IsTerminal;
                var attemptWasTerminal = run.CurrentAttempt.IsTerminal;
                run.RequestCancellation(now);
                if (!run.IsTerminal)
                {
                    if (run.CurrentAttempt.LeaseExpiresAt <= now) run.Expire(now, 0, retainTransfer: false);
                    else if (run.CurrentAttempt.LeaseToken is { } lease)
                        run.Complete(lease, now, new BackupPlatform.Domain.Backups.BackupCompletion(BackupStatus.Cancelled, BackupFailureCodes.Cancelled, null));
                }
                var checkpoints = await context.Set<TransferCheckpoint>()
                    .Where(item => item.TenantId == tenantId && item.AttemptId == attemptId)
                    .ToListAsync(cancellationToken);
                if (checkpoints.Count > 0) context.Set<TransferCheckpoint>().RemoveRange(checkpoints);
                BackupAudit.RecordCompletion(context, run, wasTerminal, attemptWasTerminal, now);
                await context.SaveChangesAsync(cancellationToken);
            }
        }
        if (await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken)
            && await TenantUsageEngine.ReleaseStaleReservationsAsync(context, tenantId, now, cancellationToken) > 0)
        {
            await TenantUsageEngine.RefreshReservedAsync(context, tenantId, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private sealed class PublishedRow
    {
        public required string FinalKey { get; init; }
        public long SizeBytes { get; init; }
        public required string Checksum { get; init; }
    }

    private sealed class ActiveRow
    {
        public Guid Id { get; init; }
        public Guid AttemptId { get; init; }
        public required string State { get; init; }
        public required string TemporaryKey { get; init; }
        public required string FinalKey { get; init; }
        public DateTimeOffset LeaseUntil { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }
    }
}
