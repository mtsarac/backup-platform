using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Tenancy;
using BackupPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Notifications;

public sealed class PostgreSqlPlatformAlertStore(DbContextOptions<PlatformDbContext> options, TimeProvider time) : IPlatformAlertStore
{
    private PlatformOperationsDbContext Open() => PlatformOperationsDbContext.Create(options);

    public async Task<T> InSessionAsync<T>(Func<IPlatformAlertSession, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended('platform-alerts', 0))", cancellationToken);
        var result = await work(new Session(context));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<(bool Acquired, T Value)> TryInSessionAsync<T>(Func<IPlatformAlertSession, Task<T>> work, T skipped, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlRawAsync("SET LOCAL idle_in_transaction_session_timeout = '300000'", cancellationToken);
        var locked = await context.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended('platform-alerts', 0)) AS \"Value\"").SingleAsync(cancellationToken);
        if (!locked) return (false, skipped);
        var result = await work(new Session(context));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (true, result);
    }

    public async Task<DateTimeOffset> GetNowAsync(CancellationToken cancellationToken)
    {
        await using var context = Open();
        return await DatabaseNowAsync(context, cancellationToken);
    }

    private static async Task<DateTimeOffset> DatabaseNowAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        var value = await context.Database.SqlQuery<DateTime>($"SELECT now() AS \"Value\"").SingleAsync(cancellationToken);
        return new DateTimeOffset(value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime());
    }

    public async Task<PlatformAlertSettings> GetSettingsAsync(PlatformAlertSettingsDefaults defaults, CancellationToken cancellationToken)
    {
        await using var context = Open();
        return await context.PlatformAlertSettings.AsNoTracking().SingleOrDefaultAsync(settings => settings.Id == PlatformAlertSettings.SingletonId, cancellationToken)
            ?? new PlatformAlertSettings(defaults.ReminderHours, defaults.HourlyCap, defaults.RecoveryNotificationsEnabled, UserId.System, time.GetUtcNow());
    }

    public async Task<PlatformAlertSettings> UpdateSettingsAsync(
        int reminderHours, int hourlyCap, bool recoveryNotificationsEnabled, UserId actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended('platform-alerts', 0))", cancellationToken);
        var settings = await context.PlatformAlertSettings.SingleOrDefaultAsync(row => row.Id == PlatformAlertSettings.SingletonId, cancellationToken);
        if (settings is null)
        {
            settings = new PlatformAlertSettings(reminderHours, hourlyCap, recoveryNotificationsEnabled, actor, now);
            context.PlatformAlertSettings.Add(settings);
        }
        else if (!settings.Update(reminderHours, hourlyCap, recoveryNotificationsEnabled, actor, now))
        {
            await transaction.CommitAsync(cancellationToken);
            return settings;
        }
        context.RecordAudit(AuditEvent.Record(now, actor, AuditActorKind.PlatformAdmin, PlatformAlertAuditActions.SettingsChanged, null,
            PlatformAlertAuditActions.SettingsTarget, PlatformAlertSettings.SingletonId.ToString(), new Dictionary<string, object?>
            {
                ["reminderHours"] = reminderHours,
                ["hourlyCap"] = hourlyCap,
                ["recoveryNotifications"] = recoveryNotificationsEnabled
            }));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return settings;
    }

    public async Task<IReadOnlyList<PlatformAlertCondition>> ListConditionsAsync(CancellationToken cancellationToken)
    {
        await using var context = Open();
        return await context.PlatformAlertConditions.AsNoTracking().OrderBy(condition => condition.Key).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PlatformAlertCondition>> ListActiveConditionsAsync(CancellationToken cancellationToken)
    {
        await using var context = Open();
        return await context.PlatformAlertConditions.AsNoTracking().Where(condition => condition.State == PlatformAlertState.Active)
            .OrderBy(condition => condition.Kind).ThenBy(condition => condition.Key).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PlatformAlertDelivery>> ListDeliveriesAsync(CancellationToken cancellationToken)
    {
        await using var context = Open();
        return await context.PlatformAlertDeliveries.AsNoTracking().OrderBy(delivery => delivery.CreatedAt).ThenBy(delivery => delivery.Id).ToListAsync(cancellationToken);
    }
    public async Task<NotificationTransportSettings?> GetTransportAsync(string key, CancellationToken cancellationToken)
    {
        await using var context = Open();
        return await context.NotificationTransports.AsNoTracking().SingleOrDefaultAsync(settings => settings.Key == key, cancellationToken);
    }


    public async Task<IReadOnlyList<PlatformAlertDeliveryWork>> ClaimDueAsync(
        string owner, string transport, DateTimeOffset now, int batchSize, TimeSpan lease, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE platform_alert_deliveries SET "Status" = 'Failed', "ErrorCode" = 'attempts_exhausted', "LeaseOwner" = NULL, "LeaseExpiresAt" = NULL,
                   "CompletedAt" = {now}, "UpdatedAt" = {now}
            WHERE "Status" = 'InProgress' AND "LeaseExpiresAt" <= {now} AND "AttemptCount" >= {maxAttempts} AND "Transport" = {transport}
            """, cancellationToken);
        var leaseUntil = now + lease;
        var ids = await context.Database.SqlQuery<Guid>($"""
            UPDATE platform_alert_deliveries d SET "Status" = 'InProgress', "LeaseOwner" = {owner}, "LeaseExpiresAt" = {leaseUntil}, "AttemptCount" = d."AttemptCount" + 1,
                   "LastAttemptAt" = {now}, "NextAttemptAt" = NULL, "UpdatedAt" = {now}
            WHERE d."Id" IN (
                SELECT "Id" FROM platform_alert_deliveries
                WHERE "Transport" = {transport} AND (("Status" = 'Pending' AND "NextAttemptAt" <= {now}) OR ("Status" = 'InProgress' AND "LeaseExpiresAt" <= {now}))
                ORDER BY COALESCE("NextAttemptAt", "LeaseExpiresAt"), "Id"
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED)
            RETURNING d."Id" AS "Value"
            """).ToListAsync(cancellationToken);
        if (ids.Count == 0) return [];
        return await (from delivery in context.PlatformAlertDeliveries.AsNoTracking()
                      join condition in context.PlatformAlertConditions.AsNoTracking() on delivery.ConditionKey equals condition.Key into conditions
                      from condition in conditions.DefaultIfEmpty()
                      where ids.Contains(delivery.Id)
                      orderby delivery.CreatedAt, delivery.Id
                      select new PlatformAlertDeliveryWork(delivery.Id, delivery.AttemptCount, delivery.Recipient, delivery.Transport,
                          delivery.Title, delivery.Body, delivery.Severity, delivery.ConditionKey, delivery.EventKey, delivery.CreatedAt,
                          condition == null ? "platform" : condition.SubjectKind,
                          condition == null ? (Guid?)null : condition.SubjectId,
                          condition == null ? "Platform" : condition.SubjectName))
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> CompleteAsync(
        Guid deliveryId, string owner, NotificationDeliveryStatus status, string? code, DateTimeOffset? nextAttemptAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var context = Open();
        if (status == NotificationDeliveryStatus.Pending
            && await (from delivery in context.PlatformAlertDeliveries
                      where delivery.Id == deliveryId
                         && !delivery.EventKey.EndsWith(".recovered")
                         && !delivery.ConditionKey.StartsWith("transport:")
                         && !delivery.ConditionKey.StartsWith("runs:")
                         && !context.PlatformAlertConditions.Any(condition => condition.Key == delivery.ConditionKey && condition.State == PlatformAlertState.Active)
                      select delivery.Id).AnyAsync(cancellationToken))
        {
            status = NotificationDeliveryStatus.Cancelled;
            code = "condition_recovered";
        }
        var terminal = status != NotificationDeliveryStatus.Pending;
        DateTimeOffset? next = terminal ? null : nextAttemptAt ?? now;
        DateTimeOffset? sentAt = status == NotificationDeliveryStatus.Sent ? now : null;
        DateTimeOffset? completedAt = terminal ? now : null;
        var rows = await context.PlatformAlertDeliveries
            .Where(delivery => delivery.Id == deliveryId && delivery.Status == NotificationDeliveryStatus.InProgress && delivery.LeaseOwner == owner)
            .ExecuteUpdateAsync(set => set
                .SetProperty(delivery => delivery.Status, status)
                .SetProperty(delivery => delivery.ErrorCode, code)
                .SetProperty(delivery => delivery.NextAttemptAt, next)
                .SetProperty(delivery => delivery.SentAt, sentAt)
                .SetProperty(delivery => delivery.CompletedAt, completedAt)
                .SetProperty(delivery => delivery.LeaseOwner, (string?)null)
                .SetProperty(delivery => delivery.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(delivery => delivery.UpdatedAt, now), cancellationToken);
        return rows == 1;
    }

    public async Task<int> PruneAsync(DateTimeOffset conditionCutoff, DateTimeOffset deliveryCutoff, CancellationToken cancellationToken)
    {
        await using var context = Open();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var deliveries = await context.PlatformAlertDeliveries
            .Where(delivery => delivery.CompletedAt != null && delivery.CompletedAt < deliveryCutoff
                && !context.PlatformAlertConditions.Any(condition => condition.Key == delivery.ConditionKey && condition.State == PlatformAlertState.Active))
            .ExecuteDeleteAsync(cancellationToken);
        var conditions = await context.PlatformAlertConditions
            .Where(condition => condition.State == PlatformAlertState.Resolved && condition.ResolvedAt < conditionCutoff)
            .ExecuteDeleteAsync(cancellationToken);
        var watermark = await context.PlatformFailedRunDigestState.AsNoTracking()
            .Where(row => row.Id == PlatformFailedRunDigestState.SingletonId)
            .Select(row => (DateTimeOffset?)row.WatermarkAt).SingleOrDefaultAsync(cancellationToken);
        var entries = watermark is { } at
            ? await context.PlatformFailedRunDigestEntries.Where(entry => entry.CompletedAt < at).ExecuteDeleteAsync(cancellationToken)
            : 0;
        await transaction.CommitAsync(cancellationToken);
        return deliveries + conditions + entries;
    }

    private sealed class Session(PlatformOperationsDbContext context) : IPlatformAlertSession
    {
        public Task<PlatformAlertCondition?> GetConditionAsync(string key) =>
            context.PlatformAlertConditions.SingleOrDefaultAsync(condition => condition.Key == key);

        public async Task<IReadOnlyList<PlatformAlertCondition>> ListActiveConditionsAsync(PlatformAlertKind kind) =>
            await context.PlatformAlertConditions.Where(condition => condition.Kind == kind && condition.State == PlatformAlertState.Active)
                .OrderBy(condition => condition.Key).ToListAsync();

        public void AddCondition(PlatformAlertCondition condition) => context.PlatformAlertConditions.Add(condition);

        public Task<bool> DeliveryExistsAsync(string idempotencyKey) =>
            context.PlatformAlertDeliveries.AnyAsync(delivery => delivery.IdempotencyKey == idempotencyKey);

        public Task<int> CountDeliveriesSinceAsync(string transport, DateTimeOffset since) =>
            context.PlatformAlertDeliveries.CountAsync(delivery => delivery.Transport == transport
                && delivery.CreatedAt >= since && delivery.Status != NotificationDeliveryStatus.Suppressed
                && !delivery.ConditionKey.StartsWith("transport:")
                && !delivery.ConditionKey.StartsWith("runs:"));

        public Task<int> CountTestDeliveriesSinceAsync(DateTimeOffset since) =>
            context.PlatformAlertDeliveries.CountAsync(delivery => delivery.ConditionKey.StartsWith("transport:") && delivery.CreatedAt >= since);

        public async Task<IReadOnlySet<(string Transport, string Recipient)>> DeliveredDestinationsAsync(string conditionKey, int activation)
        {
            var prefix = $"{conditionKey}#{activation}.";
            var destinations = await context.PlatformAlertDeliveries.AsNoTracking()
                .Where(delivery => delivery.ConditionKey == conditionKey && delivery.EventKey.StartsWith(prefix)
                    && delivery.Status == NotificationDeliveryStatus.Sent)
                .Select(delivery => new { delivery.Transport, delivery.Recipient }).Distinct().ToListAsync();
            return destinations.Select(destination => (destination.Transport, destination.Recipient)).ToHashSet();
        }

        public Task CancelOutstandingAsync(string conditionKey, int activation, string code, DateTimeOffset now)
        {
            var prefix = $"{conditionKey}#{activation}.";
            return context.PlatformAlertDeliveries
                .Where(delivery => delivery.ConditionKey == conditionKey && delivery.EventKey.StartsWith(prefix)
                    && delivery.Status == NotificationDeliveryStatus.Pending)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(delivery => delivery.Status, NotificationDeliveryStatus.Cancelled)
                    .SetProperty(delivery => delivery.ErrorCode, code)
                    .SetProperty(delivery => delivery.NextAttemptAt, (DateTimeOffset?)null)
                    .SetProperty(delivery => delivery.CompletedAt, now)
                    .SetProperty(delivery => delivery.UpdatedAt, now));
        }

        public Task<int> CancelPendingAsync(string transport, string code, DateTimeOffset now) =>
            context.PlatformAlertDeliveries
                .Where(delivery => delivery.Transport == transport && delivery.Status == NotificationDeliveryStatus.Pending)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(delivery => delivery.Status, NotificationDeliveryStatus.Cancelled)
                    .SetProperty(delivery => delivery.ErrorCode, code)
                    .SetProperty(delivery => delivery.NextAttemptAt, (DateTimeOffset?)null)
                    .SetProperty(delivery => delivery.CompletedAt, now)
                    .SetProperty(delivery => delivery.UpdatedAt, now));


        public Task<NotificationTransportSettings?> GetTransportAsync(string key) =>
            context.NotificationTransports.AsNoTracking().SingleOrDefaultAsync(settings => settings.Key == key);

        public Task<DateTimeOffset> GetNowAsync() => DatabaseNowAsync(context, CancellationToken.None);

        public async Task<IReadOnlyList<string>> ListAdministratorEmailsAsync() =>
            await (from user in context.Users.AsNoTracking()
                   join credential in context.PasswordCredentials.AsNoTracking() on user.Id equals credential.UserId
                   where user.Role == UserRole.PlatformAdmin && !user.IsManuallyDisabled
                       && !user.IsNoMembershipDisabled && user.DeletionRequestedAt == null && credential.Email != null
                   select credential.Email!).Distinct().OrderBy(email => email).ToListAsync();
        public Task<PlatformFailedRunDigestState?> GetFailedRunDigestStateAsync() =>
            context.PlatformFailedRunDigestState.SingleOrDefaultAsync(row => row.Id == PlatformFailedRunDigestState.SingletonId);

        public void AddFailedRunDigestState(PlatformFailedRunDigestState state) => context.PlatformFailedRunDigestState.Add(state);

        public async Task<IReadOnlyList<FailedRunDigestRow>> RecordFailedRunsDigestedAsync(DateTimeOffset since) =>
            await context.Database.SqlQuery<FailedRunDigestRow>($"""
                WITH facts AS MATERIALIZED (
                    SELECT f."RunId", f."At", f."TenantId", a."Status" AS "TerminalStatus",
                           a."Number" AS "AttemptNumber",
                           COALESCE(a."TerminalReason", CASE a."Status" WHEN {(int)BackupStatus.AgentLost} THEN 'AgentLost' END) AS "TerminalReason"
                    FROM backup_lifecycle_facts f
                    JOIN backup_run_attempts a ON a."Id" = f."AttemptId" AND a."TenantId" = f."TenantId"
                    WHERE f."At" >= {since} AND f."Kind" = 'BackupRunFailed'
                      AND NOT EXISTS (
                          SELECT 1 FROM platform_failed_run_digest_entries e
                          WHERE e."RunId" = f."RunId" AND e."TerminalStatus" = a."Status" AND e."AttemptNumber" = a."Number"
                      )
                    ORDER BY f."At"
                    LIMIT {FailedRunDigestPolicy.PassLimit}
                ), eligible AS MATERIALIZED (
                    SELECT facts."RunId", facts."At", facts."TenantId", facts."TerminalStatus",
                           facts."AttemptNumber", facts."TerminalReason"
                    FROM facts
                    WHERE NOT EXISTS (
                        SELECT 1 FROM backup_run_attempts newer
                        WHERE newer."RunId" = facts."RunId" AND newer."TenantId" = facts."TenantId"
                          AND newer."Number" > facts."AttemptNumber" AND newer."Status" = {(int)BackupStatus.Succeeded}
                    )
                ), inserted AS (
                    INSERT INTO platform_failed_run_digest_entries
                        ("RunId", "TerminalStatus", "AttemptNumber", "CompletedAt", "TenantId", "TerminalReason")
                    SELECT "RunId", "TerminalStatus", "AttemptNumber", "At", "TenantId", "TerminalReason" FROM eligible
                    ON CONFLICT ("RunId", "TerminalStatus", "AttemptNumber") DO NOTHING
                    RETURNING "TenantId", "TerminalReason", "CompletedAt", "RunId"
                ), grouped AS (
                    SELECT "TenantId", "TerminalReason", count(*)::int AS "Count", max("CompletedAt") AS "LatestCompletedAt",
                           (array_agg("RunId" ORDER BY "CompletedAt" DESC, "RunId" DESC))[1] AS "RepresentativeRunId"
                    FROM inserted
                    GROUP BY "TenantId", "TerminalReason"
                )
                SELECT g."TenantId" AS "TenantId", t."Name" AS "TenantName", g."TerminalReason" AS "TerminalReason",
                       g."Count" AS "Count", r."JobId" AS "RepresentativeJobId", g."RepresentativeRunId" AS "RepresentativeRunId",
                       g."LatestCompletedAt" AS "LatestCompletedAt"
                FROM grouped g
                JOIN tenants t ON t."Id" = g."TenantId"
                JOIN backup_runs r ON r."Id" = g."RepresentativeRunId" AND r."TenantId" = g."TenantId"
                """).ToListAsync();
        public void AddDelivery(PlatformAlertDelivery delivery) => context.PlatformAlertDeliveries.Add(delivery);
    }
}

public static class PlatformAlertAuditActions
{
    public const string SettingsChanged = "platform_alert_settings.changed";
    public const string SettingsTarget = "platform_alert_settings";
}
