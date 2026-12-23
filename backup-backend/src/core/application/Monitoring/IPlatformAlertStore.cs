using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Application.Monitoring;

public sealed record PlatformAlertDeliveryWork(
    Guid DeliveryId, int Attempt, string Recipient, string Transport, string Title, string Body, NotificationSeverity Severity,
    string ConditionKey, string EventKey, DateTimeOffset CreatedAt, string SubjectKind, Guid? SubjectId, string SubjectName);

public sealed record FailedRunDigestWorkspace(Guid TenantId, string TenantName, int Count, Guid RepresentativeJobId, Guid RepresentativeRunId);

public sealed record FailedRunDigestCause(Guid TenantId, string? TerminalReason, int Count);

public static class FailedRunDigestPolicy
{
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(15);
}

public sealed record PlatformAlertSettingsDefaults(int ReminderHours, int HourlyCap, bool RecoveryNotificationsEnabled);

public interface IPlatformAlertSession
{
    Task<PlatformAlertCondition?> GetConditionAsync(string key);
    Task<IReadOnlyList<PlatformAlertCondition>> ListActiveConditionsAsync(PlatformAlertKind kind);
    void AddCondition(PlatformAlertCondition condition);
    Task<bool> DeliveryExistsAsync(string idempotencyKey);
    Task<int> CountTestDeliveriesSinceAsync(DateTimeOffset since);
    Task<int> CountDeliveriesSinceAsync(string transport, DateTimeOffset since);
    Task<IReadOnlySet<(string Transport, string Recipient)>> DeliveredDestinationsAsync(string conditionKey, int activation);
    Task CancelOutstandingAsync(string conditionKey, int activation, string code, DateTimeOffset now);
    Task<int> CancelPendingAsync(string transport, string code, DateTimeOffset now);
    Task<NotificationTransportSettings?> GetTransportAsync(string key);
    Task<IReadOnlyList<string>> ListAdministratorEmailsAsync();
    Task<PlatformFailedRunDigestState?> GetFailedRunDigestStateAsync();
    void AddFailedRunDigestState(PlatformFailedRunDigestState state);
    Task<IReadOnlyList<FailedRunDigestWorkspace>> ListFailedRunDigestWorkspacesAsync(DateTimeOffset since);
    Task<IReadOnlyList<FailedRunDigestCause>> ListFailedRunDigestCausesAsync(DateTimeOffset since);
    Task<DateTimeOffset?> RecordFailedRunsDigestedAsync(DateTimeOffset since);
    Task<DateTimeOffset> GetNowAsync();
    void AddDelivery(PlatformAlertDelivery delivery);
}

public interface IPlatformAlertStore
{
    Task<T> InSessionAsync<T>(Func<IPlatformAlertSession, Task<T>> work, CancellationToken cancellationToken);
    Task<(bool Acquired, T Value)> TryInSessionAsync<T>(Func<IPlatformAlertSession, Task<T>> work, T skipped, CancellationToken cancellationToken);

    Task<DateTimeOffset> GetNowAsync(CancellationToken cancellationToken);
    Task<PlatformAlertSettings> GetSettingsAsync(PlatformAlertSettingsDefaults defaults, CancellationToken cancellationToken);
    Task<PlatformAlertSettings> UpdateSettingsAsync(int reminderHours, int hourlyCap, bool recoveryNotificationsEnabled, UserId actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<NotificationTransportSettings?> GetTransportAsync(string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<PlatformAlertCondition>> ListConditionsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<PlatformAlertCondition>> ListActiveConditionsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<PlatformAlertDelivery>> ListDeliveriesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<PlatformAlertDeliveryWork>> ClaimDueAsync(string owner, string transport, DateTimeOffset now, int batchSize, TimeSpan lease, int maxAttempts, CancellationToken cancellationToken);
    Task<bool> CompleteAsync(Guid deliveryId, string owner, NotificationDeliveryStatus status, string? code, DateTimeOffset? nextAttemptAt, DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> PruneAsync(DateTimeOffset conditionCutoff, DateTimeOffset deliveryCutoff, CancellationToken cancellationToken);
}
