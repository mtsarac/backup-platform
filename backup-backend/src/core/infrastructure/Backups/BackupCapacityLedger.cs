using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using BackupPlatform.Infrastructure.Persistence;

namespace BackupPlatform.Infrastructure.Backups;

internal static class BackupCapacityLedger
{
    private const int BatchSize = 100;
    private const int MaximumReconcileBatches = 100;

    internal static Task<int> ReleaseExpiredAsync(PlatformDbContext context, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH due AS (
                SELECT reservation."AttemptId" FROM backup_capacity_reservations reservation
                JOIN backup_run_attempts attempt ON attempt."Id" = reservation."AttemptId"
                WHERE attempt."LeaseExpiresAt" <= {now}
                ORDER BY reservation."AttemptId" LIMIT {BatchSize} FOR UPDATE OF reservation SKIP LOCKED)
            DELETE FROM backup_capacity_reservations reservation
            USING due WHERE reservation."AttemptId" = due."AttemptId"
            """, cancellationToken);

    internal static async Task ReconcileAsync(DbContextOptions<PlatformDbContext> options, DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (var batch = 0; batch < MaximumReconcileBatches; batch++)
        {
            await using var context = PlatformOperationsDbContext.Create(options);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var released = await ReleaseStaleAsync(context, now, cancellationToken);
            var acquired = await AcquireMissingAsync(context, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (released < BatchSize && acquired < BatchSize) break;
        }
        await RepairCountersAsync(options, now, cancellationToken);
    }

    private static Task<int> ReleaseStaleAsync(PlatformDbContext context, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH due AS (
                SELECT reservation."AttemptId" FROM backup_capacity_reservations reservation
                LEFT JOIN backup_run_attempts attempt ON attempt."Id" = reservation."AttemptId"
                WHERE attempt."Id" IS NULL OR attempt."Status" NOT IN (2, 3) OR attempt."LeaseExpiresAt" <= {now}
                ORDER BY reservation."AttemptId" LIMIT {BatchSize} FOR UPDATE OF reservation SKIP LOCKED)
            DELETE FROM backup_capacity_reservations reservation
            USING due WHERE reservation."AttemptId" = due."AttemptId"
            """, cancellationToken);

    private static Task<int> AcquireMissingAsync(PlatformDbContext context, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO backup_capacity_reservations ("AttemptId", "TenantId", "AgentId", "ReservedAt")
            SELECT attempt."Id", attempt."TenantId", attempt."AgentId", {now}
            FROM backup_run_attempts attempt
            WHERE attempt."Status" IN (2, 3) AND attempt."LeaseExpiresAt" > {now}
                AND NOT EXISTS (SELECT 1 FROM backup_capacity_reservations reservation WHERE reservation."AttemptId" = attempt."Id")
            ORDER BY attempt."Id" LIMIT {BatchSize}
            ON CONFLICT ("AttemptId") DO NOTHING
            """, cancellationToken);

    private static async Task RepairCountersAsync(DbContextOptions<PlatformDbContext> options, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlRawAsync("LOCK TABLE backup_capacity_counters IN EXCLUSIVE MODE", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE backup_capacity_counters SET \"Held\" = 0, \"UpdatedAt\" = {now}", cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            SELECT 'global', '00000000-0000-0000-0000-000000000000'::uuid, '00000000-0000-0000-0000-000000000000'::uuid, count(*), {now}
            FROM backup_capacity_reservations
            UNION ALL
            SELECT 'tenant', "TenantId", '00000000-0000-0000-0000-000000000000'::uuid, count(*), {now}
            FROM backup_capacity_reservations GROUP BY "TenantId"
            UNION ALL
            SELECT 'agent', "TenantId", "AgentId", count(*), {now}
            FROM backup_capacity_reservations GROUP BY "TenantId", "AgentId"
            ON CONFLICT ("Scope", "TenantId", "AgentId") DO UPDATE
            SET "Held" = EXCLUDED."Held", "UpdatedAt" = EXCLUDED."UpdatedAt"
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async Task<bool> TryAdmitAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId,
        BackupExecutionOptions limits, CancellationToken cancellationToken)
    {
        if (!await HasHeadroomAsync(context, tenantId, agentId, limits, cancellationToken))
            return false;
        var none = Guid.Empty;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO backup_capacity_counters ("Scope", "TenantId", "AgentId", "Held", "UpdatedAt")
            VALUES ('global', {none}, {none}, 0, now()),
                   ('tenant', {tenantId.Value}, {none}, 0, now()),
                   ('agent', {tenantId.Value}, {agentId.Value}, 0, now())
            ON CONFLICT ("Scope", "TenantId", "AgentId") DO NOTHING
            """, cancellationToken);
        var global = await LockHeldAsync(context, BackupCapacityScopes.Global, none, none, cancellationToken);
        var tenant = await LockHeldAsync(context, BackupCapacityScopes.Tenant, tenantId.Value, none, cancellationToken);
        var agent = await LockHeldAsync(context, BackupCapacityScopes.Agent, tenantId.Value, agentId.Value, cancellationToken);
        return global < limits.GlobalMaxConcurrentBackups
            && tenant < limits.TenantLimit(tenantId)
            && agent < limits.AgentMaxConcurrentBackups;
    }

    private static async Task<int> LockHeldAsync(PlatformDbContext context, string scope, Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        var held = await context.Database.SqlQuery<int>($"""
            SELECT "Held" AS "Value" FROM backup_capacity_counters
            WHERE "Scope" = {scope} AND "TenantId" = {tenantId} AND "AgentId" = {agentId}
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        return held.Single();
    }

    private static async Task<bool> HasHeadroomAsync(PlatformDbContext context, TenantId tenantId, AgentId agentId,
        BackupExecutionOptions limits, CancellationToken cancellationToken)
    {
        var none = Guid.Empty;
        var held = await context.Database.SqlQuery<int>($"""
            SELECT held FROM (
                SELECT 0 AS position, coalesce((SELECT "Held" FROM backup_capacity_counters WHERE "Scope" = 'global' AND "TenantId" = {none} AND "AgentId" = {none}), 0) AS held
                UNION ALL
                SELECT 1, coalesce((SELECT "Held" FROM backup_capacity_counters WHERE "Scope" = 'tenant' AND "TenantId" = {tenantId.Value} AND "AgentId" = {none}), 0)
                UNION ALL
                SELECT 2, coalesce((SELECT "Held" FROM backup_capacity_counters WHERE "Scope" = 'agent' AND "TenantId" = {tenantId.Value} AND "AgentId" = {agentId.Value}), 0)
            ) snapshot ORDER BY position
            """).ToListAsync(cancellationToken);
        return held[0] < limits.GlobalMaxConcurrentBackups
            && held[1] < limits.TenantLimit(tenantId)
            && held[2] < limits.AgentMaxConcurrentBackups;
    }
}
