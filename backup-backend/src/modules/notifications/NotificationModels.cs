using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Audit;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Notifications;

public static class NotificationAuditActions
{
    public const string ChannelCreated = "notification_channel.created";
    public const string ChannelUpdated = "notification_channel.updated";
    public const string ChannelEnabled = "notification_channel.enabled";
    public const string ChannelDisabled = "notification_channel.disabled";
    public const string ChannelDeleted = "notification_channel.deleted";
    public const string ChannelSecretRotated = "notification_channel.secret_rotated";
    public const string ChannelSecretCleared = "notification_channel.secret_cleared";
    public const string ChannelTestRequested = "notification_channel.test_requested";
    public const string ChannelVerificationRequested = "notification_channel.verification_requested";
    public const string ChannelRecipientConfirmed = "notification_channel.recipient_confirmed";
    public const string ChannelRecipientUnsubscribed = "notification_channel.recipient_unsubscribed";
    public const string PolicyUpdated = "notification_policy.updated";
    public const string TransportUpdated = "notification_transport.updated";
    public const string TransportSecretRotated = "notification_transport.secret_rotated";
    public const string TransportSecretCleared = "notification_transport.secret_cleared";
    public const string DeliveryRetried = "notification_delivery.retried";
    public const string HistoryRetentionUpdated = "notification_history.retention_updated";


    public const string ChannelTarget = "notification_channel";
    public const string PolicyTarget = "notification_policy";
    public const string TransportTarget = "notification_transport";
}

public sealed class InvalidNotificationException(string field, string code) : Exception($"Invalid notification field '{field}' ({code}).")
{
    public string Field { get; } = field;
    public string Code { get; } = code;
}

public sealed record NotificationActor(UserId UserId, AuditActorKind Kind);

public enum NotificationOutcome
{
    Changed,
    Unchanged,
    NotFound,
    TenantNotFound,
    NameTaken,
    TargetTaken,
    LimitReached,
    TransportNotConfigured,
    TestRateLimited,
    ConcurrentUpdate,
    VersionConflict
}

public sealed record NotificationResult<T>(NotificationOutcome Outcome, T? Value = default) where T : class
{
    public bool Succeeded => Outcome is NotificationOutcome.Changed or NotificationOutcome.Unchanged;
}


public sealed record LastDeliverySummary(NotificationDeliveryStatus Status, DateTimeOffset At, string? ErrorCode);

public sealed record NotificationChannelRecord(NotificationChannel Channel, LastDeliverySummary? Last);

public sealed record DeliveryFilter(NotificationDeliveryStatus? Status, NotificationChannelKind? Kind, string? EventType);

public sealed record NotificationDeliveryRecord(
    NotificationDelivery Delivery, string EventType, NotificationPhase Phase, NotificationSeverity Severity, string SubjectKind, string SubjectName);

public sealed record ChannelChange(string AuditAction, string? ObsoleteSecret = null, IReadOnlyDictionary<string, object?>? Details = null);

public sealed record ChannelMutationResult(NotificationOutcome Outcome, NotificationChannelRecord? Record = null, string? ObsoleteSecret = null);

public sealed record TransportChange(string AuditAction, string? ObsoleteSecret = null);

public sealed record TransportMutationResult(NotificationOutcome Outcome, NotificationTransportSettings? Settings = null, string? ObsoleteSecret = null);


public sealed record NotificationObservation(
    string Key, string Type, NotificationSeverity Severity, NotificationSubject Subject, DateTimeOffset OccurredAt, IReadOnlyDictionary<string, string>? Facts = null);

public sealed record ObservationSet(string Type, bool IsCondition, IReadOnlyList<NotificationObservation> Observations);

public interface INotificationObservationSource
{
    Task<IReadOnlyList<ObservationSet>> CollectAsync(NotificationPolicy policy, DateTimeOffset now, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> RetiredSubjectsAsync(TenantId tenantId, string type, IReadOnlyCollection<Guid> subjectIds, CancellationToken cancellationToken);
}

public interface INotificationSession
{
    Task<NotificationPolicy?> GetPolicyAsync();
    Task<IReadOnlyList<NotificationChannel>> ListChannelsAsync();
    Task<NotificationChannel?> GetChannelAsync(Guid id);
    Task<NotificationCondition?> GetConditionAsync(string key);
    Task<IReadOnlyList<NotificationCondition>> ListActiveConditionsAsync(string type);
    void AddCondition(NotificationCondition condition);
    Task<bool> EventExistsAsync(string dedupKey);
    Task<int> CountEventsSinceAsync(DateTimeOffset since);
    Task<int> CountTestsSinceAsync(Guid? channelId, DateTimeOffset since);
    void AddEvent(NotificationEvent notificationEvent);
    void AddDelivery(NotificationDelivery delivery);
    void Audit(NotificationActor actor, string action, string targetType, string targetId, IReadOnlyDictionary<string, object?> details);
}

public interface INotificationStore
{
    Task<IReadOnlyList<NotificationChannelRecord>?> ListChannelsAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<NotificationChannelRecord?> GetChannelAsync(TenantId tenantId, Guid id, CancellationToken cancellationToken);
    Task<ChannelMutationResult> CreateChannelAsync(NotificationChannel channel, NotificationActor actor, int maximumChannels, CancellationToken cancellationToken);
    Task<ChannelMutationResult> MutateChannelAsync(TenantId tenantId, Guid id, NotificationActor actor, Func<NotificationChannel, ChannelChange?> mutate, CancellationToken cancellationToken);
    Task<ChannelMutationResult> DeleteChannelAsync(TenantId tenantId, Guid id, NotificationActor actor, CancellationToken cancellationToken);
    Task<NotificationPolicy?> GetPolicyAsync(TenantId tenantId, CancellationToken cancellationToken);
    Task<(NotificationPolicy Policy, bool Changed)?> UpdatePolicyAsync(TenantId tenantId, NotificationActor actor, Func<NotificationPolicy, bool> apply, CancellationToken cancellationToken);
    Task<PagedResult<NotificationDeliveryRecord>> ListDeliveriesAsync(TenantId tenantId, DeliveryFilter filter, ListQuery query, CancellationToken cancellationToken);
    Task<PagedResult<NotificationDeliveryRecord>> ListFailedDeliveriesAsync(ListQuery query, DeliveryFilter filter, CancellationToken cancellationToken);
    Task<bool> RetryFailedDeliveryAsync(Guid id, NotificationActor actor, CancellationToken cancellationToken);
    Task<int> GetHistoryRetentionDaysAsync(CancellationToken cancellationToken);
    Task SetHistoryRetentionDaysAsync(int days, NotificationActor actor, CancellationToken cancellationToken);
    Task<NotificationTransportSettings?> GetTransportAsync(string key, CancellationToken cancellationToken);
    Task<TransportMutationResult> MutateTransportAsync(string key, NotificationActor actor, Func<NotificationTransportSettings, TransportChange?> mutate, CancellationToken cancellationToken, string? expectedVersion = null, bool enforceVersion = false);

    Task<IReadOnlyList<NotificationPolicy>> ListEnabledPoliciesAsync(CancellationToken cancellationToken);
    Task<bool> InTenantSessionAsync(TenantId tenantId, Func<INotificationSession, Task> work, CancellationToken cancellationToken);

    Task<IReadOnlyList<DeliveryWork>> ClaimDueAsync(string owner, DateTimeOffset now, int batchSize, TimeSpan lease, int maxAttempts, CancellationToken cancellationToken);
    Task<bool> CompleteAsync(Guid deliveryId, string owner, int attempt, DeliveryResult result, DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> PruneAsync(DateTimeOffset olderThan, CancellationToken cancellationToken);
}

public sealed record NotificationEventSnapshot(
    Guid Id, string Type, NotificationPhase Phase, NotificationSeverity Severity, string SubjectKind, Guid? SubjectId, string SubjectName,
    IReadOnlyDictionary<string, string> Facts, DateTimeOffset OccurredAt);

public sealed record DeliveryWork(
    Guid DeliveryId, TenantId TenantId, int Attempt, NotificationChannelKind Kind, Guid ChannelId, string? Target, WebhookAuthentication Authentication,
    string? SecretReference, NotificationEventSnapshot Event, DeliverySkip? Skip);

public sealed record DeliverySkip(NotificationDeliveryStatus Status, string Code);

public sealed record DeliveryResult(NotificationDeliveryStatus Status, string? Code = null, DateTimeOffset? NextAttemptAt = null);


public sealed record NotificationChannelView(
    Guid Id, string Kind, string Name, string TargetDisplay, bool Enabled, bool? RecipientVerified, string Authentication, bool HasSecret, DateTimeOffset? SecretUpdatedAt,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, LastDeliveryView? LastDelivery);

public sealed record LastDeliveryView(string Status, DateTimeOffset At, string? ErrorCode);

public sealed record NotificationPolicyView(
    bool Enabled, IReadOnlyList<string> EventTypes, string MinimumSeverity, IReadOnlyList<string> ChannelKinds, bool RecoveryNotifications,
    int StaleAfterHours, int AgentOfflineAfterMinutes, int ReminderIntervalHours, int MaxNotificationsPerHour, DateTimeOffset? UpdatedAt,
    bool EmailAvailable, bool SmsAvailable);

public sealed record NotificationDeliveryView(
    Guid Id, Guid EventId, string EventType, string Phase, string Severity, string SubjectKind, string SubjectName, string ChannelKind, string ChannelName,
    string TargetDisplay, string Status, int Attempts, string? ErrorCode, DateTimeOffset? NextAttemptAt, DateTimeOffset? SentAt, DateTimeOffset CreatedAt);

public sealed record NotificationTransportView(
    string Key, bool Enabled, bool Configured, IReadOnlyDictionary<string, string> Configuration, bool HasSecret, DateTimeOffset? SecretUpdatedAt, DateTimeOffset? UpdatedAt, string? Version = null);

public sealed record PolicyCommand(
    bool? Enabled, IReadOnlyList<string>? EventTypes, string? MinimumSeverity, IReadOnlyList<string>? ChannelKinds, bool? RecoveryNotifications,
    int? StaleAfterHours, int? AgentOfflineAfterMinutes, int? ReminderIntervalHours, int? MaxNotificationsPerHour,
    IReadOnlyList<string>? HiddenEventTypes = null, IReadOnlyList<NotificationChannelKind>? HiddenChannelKinds = null);

public sealed record CreateChannelCommand(string? Kind, string? Name, string? Target, string? Authentication, string? Secret);

public sealed record UpdateChannelCommand(string? Name, string? Target, string? Authentication);

public sealed record TransportCommand(bool Enabled, IReadOnlyDictionary<string, string?> Values, string? Version = null, bool CheckVersion = false);
