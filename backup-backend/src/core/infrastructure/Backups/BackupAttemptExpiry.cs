using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal static class BackupAttemptExpiry
{
    internal static async Task<bool?> PlanRetainTransferAsync(PlatformDbContext context, TenantId tenantId, BackupRun run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var attempt = run.CurrentAttempt;
        var activeUpload = await context.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM central_upload_sessions
            WHERE "TenantId" = {tenantId.Value} AND "AttemptId" = {attempt.Id}
              AND "State" IN ('Open', 'Publishing') AND "LeaseUntil" > {now}
            LIMIT 1
            """).AnyAsync(cancellationToken);
        if (activeUpload) return null;
        var retained = await context.Set<TransferCheckpoint>()
            .AnyAsync(x => x.TenantId == tenantId && x.AttemptId == attempt.Id, cancellationToken);
        if (run.CancellationRequestedAt.HasValue && attempt.Status is BackupStatus.Leased or BackupStatus.Running && attempt.LeaseExpiresAt <= now)
            context.Set<TransferCheckpoint>().RemoveRange(await context.Set<TransferCheckpoint>()
                .Where(x => x.TenantId == tenantId && x.AttemptId == attempt.Id).ToListAsync(cancellationToken));
        return retained;
    }

    internal static bool Apply(BackupRun run, DateTimeOffset now, Func<double> jitter, bool retainTransfer) =>
        run.Expire(now, jitter(), retainTransfer);
}
