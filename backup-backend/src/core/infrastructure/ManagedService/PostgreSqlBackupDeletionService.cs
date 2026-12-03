using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Infrastructure.Notifications;
using BackupPlatform.Infrastructure.Persistence;
using BackupPlatform.ManagedService.Administration;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.ManagedService;

/// <summary>
/// Everything here is decided by the database under the tenant lock, so any number of nodes may run it. Deletion never touches storage itself: it moves
/// replicas to DeletePending through <see cref="BackupArtifact.RequestDelete"/>, and the retention workers delete them after the artifact's grace period.
/// </summary>
public sealed class PostgreSqlBackupDeletionService(DbContextOptions<PlatformDbContext> options, BackupDeletionOptions deletion) : IBackupDeletionService
{
    private const int TenantBatch = 50;
    private const int ArtifactBatch = 200;

    public async Task<BackupDeletionReport> RunOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        now = now.ToUniversalTime();
        var warnings = 0;
        var requested = 0;
        await using (var scan = PlatformOperationsDbContext.Create(options))
        {
            // Unlocked and possibly stale on purpose: it only nominates tenants, the locked re-read below decides.
            var warn = await scan.Tenants.AsNoTracking()
                .Where(t => t.BackupDeletionDeadline != null && !t.BackupDeletionPaused && t.BackupDeletionStartsAt <= now && t.BackupDeletionDeadline > now
                    && t.BackupDeletionDeadline <= now + deletion.FirstWarning)
                .OrderBy(t => t.BackupDeletionDeadline).Select(t => t.Id).Take(TenantBatch).ToListAsync(cancellationToken);
            foreach (var tenantId in warn) warnings += await WarnAsync(tenantId, now, cancellationToken);
            var due = await scan.Tenants.AsNoTracking()
                .Where(t => (t.DeletionRequestedAt != null || (t.BackupDeletionDeadline != null && !t.BackupDeletionPaused && t.BackupDeletionDeadline <= now))
                    && scan.BackupReplicas.Any(r => r.TenantId == t.Id && r.Status == BackupReplicaStatus.Available))
                .OrderBy(t => t.BackupDeletionDeadline).Select(t => t.Id).Take(TenantBatch).ToListAsync(cancellationToken);
            foreach (var tenantId in due) requested += await RequestDeletionAsync(tenantId, now, cancellationToken);
        }
        return new BackupDeletionReport(warnings, requested, await RecordDeletedAsync(cancellationToken));
    }

    private async Task<int> WarnAsync(Domain.Identity.TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken)) return 0;
        var tenant = await context.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant.BackupDeletionDeadline is not { } deadline || tenant.BackupDeletionPaused || tenant.BackupDeletionStartsAt > now || deadline <= now || deadline - now > deletion.FirstWarning) return 0;
        var final = deadline - now <= deletion.FinalWarning;
        var days = (int)Math.Ceiling((deadline - now).TotalDays);
        var dedupKey = $"backup_deletion_warning:{(final ? "final" : "first")}:{deadline.UtcTicks}";
        if (await context.NotificationEvents.AnyAsync(e => e.TenantId == tenantId && e.DedupKey == dedupKey, cancellationToken)) return 0;
        var notification = new NotificationEvent(
            Guid.NewGuid(), tenantId, NotificationEventTypes.BackupDeletionWarning, NotificationPhase.Raised,
            final ? NotificationSeverity.Warning : NotificationSeverity.Info, new NotificationSubject("tenant", tenantId.Value, "Backup deletion"),
            new Dictionary<string, string> { ["daysLeft"] = days.ToString(System.Globalization.CultureInfo.InvariantCulture), ["deadline"] = deadline.ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
            dedupKey, now, now);
        await UserNotificationWriter.RecordAsync(context, notification, [], platformAdmins: false, tenantAdmins: true, except: null, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return 1;
    }

    private async Task<int> RequestDeletionAsync(Domain.Identity.TenantId tenantId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await TenantUsageEngine.LockTenantAsync(context, tenantId, cancellationToken)) return 0;
        var tenant = await context.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, cancellationToken);
        var tenantDeletion = tenant.DeletionRequestedAt is not null;
        if (!tenantDeletion && (tenant.BackupDeletionDeadline is not { } due || tenant.BackupDeletionPaused || due > now)) return 0;
        var artifacts = await context.BackupArtifacts.Include(a => a.Replicas)
            .Where(a => a.TenantId == tenantId && a.Replicas.Any(r => r.Status == BackupReplicaStatus.Available))
            .OrderBy(a => a.Id).Take(ArtifactBatch).AsSplitQuery().ToListAsync(cancellationToken);
        var moved = artifacts.Count(a => a.RequestDelete(now, null, tenantDeletion ? BackupDeleteReason.Manual : BackupDeleteReason.PlanExpired) == BackupArtifactDeleteOutcome.Requested);
        if (moved == 0) return 0;
        context.RecordAudit(AuditEvent.Record(now, UserId.System, AuditActorKind.System, "backup_deletion.requested", tenantId, "tenant", tenantId.Value.ToString("D"),
            new Dictionary<string, object?> { ["artifacts"] = moved, ["deadline"] = tenant.BackupDeletionDeadline, ["reason"] = tenantDeletion ? "tenant_deletion" : BackupDeletionRecord.SubscriptionExpired }));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return 0; // a delete worker claimed a replica meanwhile; the next pass sees the committed state
        }
        await transaction.CommitAsync(cancellationToken);
        return moved;
    }

    /// <summary>
    /// A backup is recorded once every one of its replicas is physically gone. One idempotent statement (unique by artifact), restricted to tenants
    /// that have a deadline; shortcut: it scans those tenants' artifacts each pass, so index the reason if that ever gets slow.
    /// </summary>
    private async Task<int> RecordDeletedAsync(CancellationToken cancellationToken)
    {
        await using var context = PlatformOperationsDbContext.Create(options);
        return await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO backup_deletion_records ("Id", "TenantId", "JobId", "ArtifactId", "SizeBytes", "CreatedAt", "DeletedAt", "Reason")
            SELECT gen_random_uuid(), a."TenantId", run."JobId", a."Id", a."SizeBytes", a."CreatedAt", max(r."DeletedAt"), {BackupDeletionRecord.SubscriptionExpired}
            FROM backup_artifacts a
            JOIN backup_replicas r ON r."ArtifactId" = a."Id" AND r."TenantId" = a."TenantId"
            JOIN backup_run_attempts att ON att."Id" = a."AttemptId" AND att."TenantId" = a."TenantId"
            JOIN backup_runs run ON run."Id" = att."RunId" AND run."TenantId" = att."TenantId"
            WHERE a."TenantId" IN (SELECT "Id" FROM tenants WHERE "BackupDeletionDeadline" IS NOT NULL)
            GROUP BY a."TenantId", run."JobId", a."Id", a."SizeBytes", a."CreatedAt"
            HAVING bool_and(r."Status" = 'Deleted') AND bool_or(r."DeleteReason" = 'PlanExpired')
            ON CONFLICT ("ArtifactId") DO NOTHING
            """, cancellationToken);
    }
}
