using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Infrastructure.Backups;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Entitlement;
using BackupPlatform.ManagedService.Quota;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BackupPlatform.Infrastructure.ManagedService;

public sealed class CentralUploadSessionStore(DbContextOptions<PlatformDbContext> options)
{
    public async Task<bool> TryOpenAsync(BackupLeaseCommand command, Guid sessionId, string temporaryKey, string finalKey,
        long sizeBytes, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        if (sessionId == Guid.Empty || sizeBytes <= 0 || leaseDuration <= TimeSpan.Zero
            || !ManagedBackupLayout.TryParseStorageKey(finalKey, out var final) || final is null || final.IsPartial
            || !ManagedBackupLayout.TryParseStorageKey(temporaryKey, out var temporary) || temporary is null || !temporary.IsPartial
            || !ManagedBackupLayout.IsPartialSibling(finalKey, temporaryKey)) return false;
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await BackupRunQueries.LockAgentAsync(context, command.TenantId, command.AgentId, cancellationToken)) return false;
        var run = await BackupRunQueries.Runs(context).SingleOrDefaultAsync(run => run.TenantId == command.TenantId && run.AgentId == command.AgentId
            && run.Attempts.Any(attempt => attempt.Id == command.AttemptId), cancellationToken);
        if (run is null || run.CurrentAttempt.Id != command.AttemptId || run.CurrentAttempt.Status != BackupStatus.Running
            || !run.CurrentAttempt.HasLease(command.LeaseToken, command.Now)
            || final.TenantId != command.TenantId.Value || final.JobId != run.JobId || final.RunId != run.Id || final.AttemptId != command.AttemptId
            || !run.Configuration.Destinations.Any(destination => destination.StorageProvider == StorageProviderTypes.Central)) return false;
        var published = await context.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM central_upload_sessions
            WHERE "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId} AND "State" = 'Published' LIMIT 1
            """).AnyAsync(cancellationToken);
        if (published) return false;
        if (!await TenantUsageEngine.LockTenantAsync(context, command.TenantId, cancellationToken)) return false;
        var policy = await TenantUsageEngine.ResolvePolicyAsync(context, command.TenantId, cancellationToken);
        var entitlement = await PostgreSqlTenantEntitlementReader.ResolveAsync(context, command.TenantId, command.Now, cancellationToken);
        if (!policy.IncludedStorageScopes.IncludesEverything || entitlement.DenialCode(EntitlementOperation.StartNewBackupRun) is not null
            || entitlement.StorageLimit is null) return false;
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
                && row.TenantId == command.TenantId && EF.Property<bool>(row, "TrackingOnly"), cancellationToken)) return false;
            if (policy.EnforcementMode != QuotaEnforcementMode.BlockNewBackups) return false;
            var (granted, _) = await PostgreSqlBackupAdmissionPolicy.AdjustQuotaReservationAsync(context, command.TenantId, run,
                command.AttemptId, sizeBytes, command.Now, cancellationToken);
            if (!granted) return false;
        }
        var reservation = await context.QuotaReservations.AsNoTracking().AnyAsync(row => row.RunId == run.Id
            && row.TenantId == command.TenantId && row.ReleasedAt == null, cancellationToken);
        if (!reservation) return false;
        try
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO central_upload_sessions ("Id", "TenantId", "AttemptId", "ReservationId", "State", "TemporaryKey", "FinalKey", "LeaseUntil", "CreatedAt", "UpdatedAt")
                VALUES ({sessionId}, {command.TenantId.Value}, {command.AttemptId}, {run.Id}, 'Open', {temporaryKey}, {finalKey}, {command.Now.Add(leaseDuration)}, {command.Now}, {command.Now})
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation) { return false; }
    }

    public async Task<bool> ExtendAsync(BackupLeaseCommand command, Guid sessionId, long bytesWritten, TimeSpan leaseDuration, CancellationToken cancellationToken)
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
        var changed = await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE central_upload_sessions SET "BytesWritten" = {bytesWritten}, "LeaseUntil" = GREATEST("LeaseUntil", {command.Now.Add(leaseDuration)}), "UpdatedAt" = {command.Now}
            WHERE "Id" = {sessionId} AND "TenantId" = {command.TenantId.Value} AND "AttemptId" = {command.AttemptId}
              AND "State" = 'Open' AND "LeaseUntil" > {command.Now} AND "BytesWritten" <= {bytesWritten}
            """, cancellationToken);
        if (changed != 1) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
