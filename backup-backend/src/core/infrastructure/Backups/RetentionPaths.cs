using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Backups;

internal static class RetentionPaths
{
    internal static async Task<Guid?> JobIdAsync(PlatformDbContext context, TenantId tenantId, Guid attemptId, CancellationToken cancellationToken) =>
        await (from attempt in context.BackupRunAttempts.AsNoTracking()
               join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
               where attempt.TenantId == tenantId && attempt.Id == attemptId
               select (Guid?)run.JobId).SingleOrDefaultAsync(cancellationToken);

    internal static async Task<BackupRetentionPolicy?> PolicyAsync(PlatformDbContext context, TenantId tenantId, Guid attemptId, CancellationToken cancellationToken) =>
        await (from attempt in context.BackupRunAttempts.AsNoTracking()
               join run in context.BackupRuns.AsNoTracking() on new { attempt.RunId, attempt.TenantId } equals new { RunId = run.Id, run.TenantId }
               join job in context.BackupJobs.AsNoTracking() on new { run.JobId, run.TenantId } equals new { JobId = job.Id, job.TenantId }
               where attempt.TenantId == tenantId && attempt.Id == attemptId
               select (BackupRetentionPolicy?)job.RetentionPolicy).SingleOrDefaultAsync(cancellationToken);

    internal static async Task<IReadOnlySet<Guid>> PinnedReplicaIdsAsync(PlatformDbContext context, TenantId tenantId, CancellationToken cancellationToken) =>
        (await context.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT pin."ReplicaId" AS "Value"
            FROM restore_replica_pins pin
            JOIN backup_replicas replica ON replica."Id" = pin."ReplicaId" AND replica."TenantId" = pin."TenantId"
            WHERE pin."ReleasedAt" IS NULL AND pin."TenantId" = {tenantId.Value}
            """).ToListAsync(cancellationToken)).ToHashSet();
}
