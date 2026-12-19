using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
}
