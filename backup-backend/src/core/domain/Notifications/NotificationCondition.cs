using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Notifications;

public enum NotificationConditionDecision
{
    None = 0,
    Raise = 1,
    Remind = 2,
    Recover = 3
}

public sealed record NotificationSubject(string Kind, Guid? Id, string Name);

public sealed class NotificationCondition : ITenantOwned
{
    public const int MaximumKeyLength = 200;

    private NotificationCondition()
    {
        TenantId = null!;
        Key = null!;
        Type = null!;
        SubjectKind = null!;
        SubjectName = null!;
    }

    public NotificationCondition(Guid id, TenantId tenantId, string key, string type, NotificationSubject subject, DateTimeOffset now)
    {
        BackupGuard.Id(id);
        ArgumentNullException.ThrowIfNull(tenantId);
        BackupGuard.Text(key, MaximumKeyLength);
        if (!NotificationEventTypes.IsSelectable(type)) throw new ArgumentException("Unknown event type.", nameof(type));
        Id = id;
        TenantId = tenantId;
        Key = key;
        Type = type;
        SubjectKind = subject.Kind;
        SubjectId = subject.Id;
        SubjectName = subject.Name;
        Severity = NotifiedSeverity = NotificationSeverity.Info;
        LastObservedAt = BackupGuard.Timestamp(now);
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public string Key { get; private set; }
    public string Type { get; private set; }
    public string SubjectKind { get; private set; }
    public Guid? SubjectId { get; private set; }
    public string SubjectName { get; private set; }
    public NotificationSeverity Severity { get; private set; }
    public bool IsActive { get; private set; }
    public int Activations { get; private set; }
    public int Sequence { get; private set; }
    public bool Notified { get; private set; }
    public NotificationSeverity NotifiedSeverity { get; private set; }
    public DateTimeOffset? ActiveSince { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public DateTimeOffset LastObservedAt { get; private set; }
    public DateTimeOffset? LastNotifiedAt { get; private set; }
    public int SuppressedCount { get; private set; }

    public string EventKey(NotificationConditionDecision decision) =>
        decision == NotificationConditionDecision.Recover ? $"{Key}#{Activations}.recovered" : $"{Key}#{Activations}.{Sequence}";

    public NotificationConditionDecision ObserveActive(
        NotificationSubject subject, NotificationSeverity severity, bool admitted, TimeSpan reminderInterval, TimeSpan flapCooldown, DateTimeOffset now)
    {
        var at = BackupGuard.Timestamp(now);
        SubjectName = subject.Name;
        Severity = severity;
        if (!IsActive || at - LastObservedAt >= TimeSpan.FromMinutes(10)) LastObservedAt = at;
        if (!IsActive)
        {
            IsActive = true;
            Activations++;
            Sequence = 0;
            Notified = false;
            ActiveSince = at;
            ResolvedAt = null;
        }
        if (!admitted) return NotificationConditionDecision.None;
        if (!Notified)
        {
            if (LastNotifiedAt is { } last && at - last < flapCooldown)
            {
                SuppressedCount++;
                return NotificationConditionDecision.None;
            }
            return Notify(severity, at);
        }
        if (severity > NotifiedSeverity) return Notify(severity, at);
        if (reminderInterval > TimeSpan.Zero && at - LastNotifiedAt!.Value >= reminderInterval)
        {
            LastNotifiedAt = at;
            Sequence++;
            return NotificationConditionDecision.Remind;
        }
        return NotificationConditionDecision.None;
    }

    public NotificationConditionDecision ObserveResolved(bool recoveryAdmitted, DateTimeOffset now)
    {
        if (!IsActive) return NotificationConditionDecision.None;
        var at = BackupGuard.Timestamp(now);
        IsActive = false;
        ResolvedAt = at;
        LastObservedAt = at;
        var wasNotified = Notified;
        Notified = false;
        if (!wasNotified || !recoveryAdmitted) return NotificationConditionDecision.None;
        return NotificationConditionDecision.Recover;
    }

    private NotificationConditionDecision Notify(NotificationSeverity severity, DateTimeOffset at)
    {
        Notified = true;
        NotifiedSeverity = severity;
        LastNotifiedAt = at;
        Sequence++;
        return NotificationConditionDecision.Raise;
    }
}
