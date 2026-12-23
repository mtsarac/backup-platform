using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Domain.Monitoring;

public enum PlatformAlertKind
{
    AreaCapacity = 1,
    SilentAgents = 2,
    CertificateExpiry = 3
}

public enum PlatformAlertDecision
{
    None = 0,
    Raise = 1,
    Remind = 2,
    Recover = 3
}

public sealed record PlatformAlertObservation(
    string Key,
    PlatformAlertKind Kind,
    string SubjectKind,
    Guid? SubjectId,
    string Subject,
    NotificationSeverity Severity,
    bool IsActive,
    string Title,
    string Body,
    int Count = 0,
    bool Deliverable = true,
    bool Readable = true);

public sealed class PlatformAlertCondition
{
    public const int MaximumKeyLength = 200;
    public const int MaximumSubjectLength = 100;
    public static readonly TimeSpan CountIncreaseInterval = TimeSpan.FromHours(1);

    private PlatformAlertCondition()
    {
        Key = null!;
        SubjectKind = null!;
        SubjectName = null!;
    }

    public PlatformAlertCondition(Guid id, string key, PlatformAlertKind kind, string subjectKind, Guid? subjectId, string subjectName, DateTimeOffset now)
    {
        BackupGuard.Id(id);
        BackupGuard.Text(key, MaximumKeyLength);
        BackupGuard.Text(subjectKind, 32);
        BackupGuard.Text(subjectName, MaximumSubjectLength);
        Id = id;
        Key = key;
        Kind = kind;
        SubjectKind = subjectKind;
        SubjectId = subjectId;
        SubjectName = subjectName;
        Severity = NotifiedSeverity = NotificationSeverity.Info;
        State = PlatformAlertState.Resolved;
        LastObservedAt = BackupGuard.Timestamp(now);
    }

    public Guid Id { get; private set; }
    public string Key { get; private set; }
    public PlatformAlertKind Kind { get; private set; }
    public string SubjectKind { get; private set; }
    public Guid? SubjectId { get; private set; }
    public string SubjectName { get; private set; }
    public NotificationSeverity Severity { get; private set; }
    public PlatformAlertState State { get; private set; }
    public int Activations { get; private set; }
    public int Sequence { get; private set; }
    public bool Notified { get; private set; }
    public NotificationSeverity NotifiedSeverity { get; private set; }
    public int? LastNotifiedCount { get; private set; }
    public int? LastObservedCount { get; private set; }
    public DateTimeOffset? FirstSeenAt { get; private set; }
    public DateTimeOffset LastObservedAt { get; private set; }
    public DateTimeOffset? LastNotifiedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public int SuppressedCount { get; private set; }

    public bool IsActive => State == PlatformAlertState.Active;

    public string EventKey(PlatformAlertDecision decision) =>
        decision == PlatformAlertDecision.Recover ? $"{Key}#{Activations}.recovered" : $"{Key}#{Activations}.{Sequence}";

    public PlatformAlertDecision ObserveActive(PlatformAlertObservation observation, bool admitted, TimeSpan reminderInterval, DateTimeOffset now)
    {
        var at = BackupGuard.Timestamp(now);
        var previousCount = LastObservedCount;
        SubjectName = observation.Subject;
        SubjectId = observation.SubjectId;
        Severity = observation.Severity;
        LastObservedAt = at;
        LastObservedCount = observation.Count;
        if (!IsActive)
        {
            State = PlatformAlertState.Active;
            Activations++;
            Sequence = 0;
            Notified = false;
            FirstSeenAt ??= at;
            ResolvedAt = null;
        }
        if (!admitted) return PlatformAlertDecision.None;
        if (!Notified) return Notify(observation.Severity, observation.Count, at);
        if (observation.Severity > NotifiedSeverity) return Notify(observation.Severity, observation.Count, at);
        var fell = previousCount is { } previous && observation.Count < previous;
        if (observation.Count < LastNotifiedCount) LastNotifiedCount = observation.Count;
        LastNotifiedCount ??= observation.Count;
        if (!fell && observation.Severity >= NotificationSeverity.Critical && observation.Count > LastNotifiedCount!.Value
            && at - LastNotifiedAt!.Value >= CountIncreaseInterval)
            return Notify(observation.Severity, observation.Count, at);
        if (observation.Severity >= NotificationSeverity.Critical && reminderInterval > TimeSpan.Zero && at - LastNotifiedAt!.Value >= reminderInterval)
        {
            LastNotifiedAt = at;
            LastNotifiedCount = observation.Count;
            Sequence++;
            return PlatformAlertDecision.Remind;
        }
        return PlatformAlertDecision.None;
    }

    public PlatformAlertDecision ObserveResolved(bool recoveryAdmitted, int count, DateTimeOffset now)
    {
        if (!IsActive || count > 0) return PlatformAlertDecision.None;
        var at = BackupGuard.Timestamp(now);
        State = PlatformAlertState.Resolved;
        ResolvedAt = at;
        LastObservedAt = at;
        var wasNotified = Notified;
        Notified = false;
        return wasNotified && recoveryAdmitted ? PlatformAlertDecision.Recover : PlatformAlertDecision.None;
    }

    public void RecordSuppressed() => SuppressedCount++;

    private PlatformAlertDecision Notify(NotificationSeverity severity, int count, DateTimeOffset at)
    {
        Notified = true;
        NotifiedSeverity = severity;
        LastNotifiedCount = count;
        LastNotifiedAt = at;
        Sequence++;
        return PlatformAlertDecision.Raise;
    }
}

public enum PlatformAlertState
{
    Active = 1,
    Resolved = 2
}

public sealed class PlatformAlertDelivery
{
    public const int MaximumRecipientLength = 254;
    public const int MaximumIdempotencyKeyLength = 512;
    public const int MaximumSubjectLength = 200;
    public const int MaximumBodyLength = 2000;
    public const string EmailTransport = "email";
    public const string WebhookTransport = "webhook";

    private PlatformAlertDelivery()
    {
        ConditionKey = null!;
        EventKey = null!;
        Recipient = null!;
        Transport = null!;
        IdempotencyKey = null!;
        Title = null!;
        Body = null!;
    }

    public PlatformAlertDelivery(
        Guid id, string conditionKey, string eventKey, string recipient, string transport, string title, string body,
        NotificationSeverity severity, DateTimeOffset now, string? suppressedCode = null)
    {
        BackupGuard.Id(id);
        BackupGuard.Text(conditionKey, PlatformAlertCondition.MaximumKeyLength);
        BackupGuard.Text(eventKey, PlatformAlertCondition.MaximumKeyLength + 40);
        BackupGuard.Text(recipient, MaximumRecipientLength);
        BackupGuard.Text(transport, 16);
        BackupGuard.Text(title, MaximumSubjectLength);
        BackupGuard.Text(body, MaximumBodyLength);
        Id = id;
        ConditionKey = conditionKey;
        EventKey = eventKey;
        Recipient = recipient;
        Transport = transport;
        IdempotencyKey = KeyOf(eventKey, recipient, transport);
        Title = title;
        Body = body;
        Severity = severity;
        CreatedAt = UpdatedAt = BackupGuard.Timestamp(now);
        if (suppressedCode is null)
        {
            Status = NotificationDeliveryStatus.Pending;
            NextAttemptAt = CreatedAt;
        }
        else
        {
            Status = NotificationDeliveryStatus.Suppressed;
            ErrorCode = suppressedCode;
            CompletedAt = CreatedAt;
        }
    }

    public Guid Id { get; private set; }
    public string ConditionKey { get; private set; }
    public string EventKey { get; private set; }
    public string Recipient { get; private set; }
    public string Transport { get; private set; }
    public string IdempotencyKey { get; private set; }
    public string Title { get; private set; }
    public string Body { get; private set; }
    public NotificationSeverity Severity { get; private set; }
    public NotificationDeliveryStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? ErrorCode { get; private set; }
    public string? LeaseOwner { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static string KeyOf(string eventKey, string recipient, string transport)
    {
        BackupGuard.Text(eventKey, PlatformAlertCondition.MaximumKeyLength + 40);
        BackupGuard.Text(recipient, MaximumRecipientLength);
        BackupGuard.Text(transport, 16);
        return $"{eventKey}|{transport}|{recipient}";
    }

    public bool Claim(string owner, DateTimeOffset now, TimeSpan lease)
    {
        if (Status != NotificationDeliveryStatus.Pending || NextAttemptAt > now) return false;
        AttemptCount++;
        Status = NotificationDeliveryStatus.InProgress;
        LeaseOwner = owner;
        LeaseExpiresAt = now + lease;
        LastAttemptAt = UpdatedAt = BackupGuard.Timestamp(now);
        return true;
    }

    public void Complete(NotificationDeliveryStatus status, string? code, DateTimeOffset? nextAttemptAt, DateTimeOffset now)
    {
        if (status is not (NotificationDeliveryStatus.Pending or NotificationDeliveryStatus.Sent or NotificationDeliveryStatus.Failed))
            throw new ArgumentOutOfRangeException(nameof(status));
        Status = status;
        ErrorCode = code;
        NextAttemptAt = status == NotificationDeliveryStatus.Pending ? nextAttemptAt : null;
        LeaseOwner = null;
        LeaseExpiresAt = null;
        CompletedAt = status == NotificationDeliveryStatus.Pending ? null : now;
        if (status == NotificationDeliveryStatus.Sent) SentAt = now;
        UpdatedAt = BackupGuard.Timestamp(now);
    }
}

public sealed class PlatformAlertSettings
{
    public const int SingletonId = 1;
    public const int MinimumReminderHours = 0;
    public const int MaximumReminderHours = 168;
    public const int MinimumHourlyCap = 1;
    public const int MaximumHourlyCap = 200;

    private PlatformAlertSettings()
    {
        UpdatedBy = null!;
    }

    public PlatformAlertSettings(int reminderHours, int hourlyCap, bool recoveryNotificationsEnabled, UserId updatedBy, DateTimeOffset now)
    {
        if (reminderHours is < MinimumReminderHours or > MaximumReminderHours) throw new ArgumentOutOfRangeException(nameof(reminderHours));
        if (hourlyCap is < MinimumHourlyCap or > MaximumHourlyCap) throw new ArgumentOutOfRangeException(nameof(hourlyCap));
        ArgumentNullException.ThrowIfNull(updatedBy);
        Id = SingletonId;
        ReminderHours = reminderHours;
        HourlyCap = hourlyCap;
        RecoveryNotificationsEnabled = recoveryNotificationsEnabled;
        UpdatedBy = updatedBy;
        UpdatedAt = BackupGuard.Timestamp(now);
    }

    public int Id { get; private set; } = SingletonId;
    public int ReminderHours { get; private set; }
    public int HourlyCap { get; private set; }
    public bool RecoveryNotificationsEnabled { get; private set; }
    public UserId UpdatedBy { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool Update(int reminderHours, int hourlyCap, bool recoveryNotificationsEnabled, UserId updatedBy, DateTimeOffset now)
    {
        if (reminderHours is < MinimumReminderHours or > MaximumReminderHours) throw new ArgumentOutOfRangeException(nameof(reminderHours));
        if (hourlyCap is < MinimumHourlyCap or > MaximumHourlyCap) throw new ArgumentOutOfRangeException(nameof(hourlyCap));
        ArgumentNullException.ThrowIfNull(updatedBy);
        if (ReminderHours == reminderHours && HourlyCap == hourlyCap && RecoveryNotificationsEnabled == recoveryNotificationsEnabled) return false;
        ReminderHours = reminderHours;
        HourlyCap = hourlyCap;
        RecoveryNotificationsEnabled = recoveryNotificationsEnabled;
        UpdatedBy = updatedBy;
        UpdatedAt = BackupGuard.Timestamp(now);
        return true;
    }
}

public sealed class PlatformFailedRunDigestState
{
    public const int SingletonId = 1;

    private PlatformFailedRunDigestState() { }

    public PlatformFailedRunDigestState(DateTimeOffset watermarkAt, DateTimeOffset? lastDigestAt)
    {
        Id = SingletonId;
        WatermarkAt = BackupGuard.Timestamp(watermarkAt);
        LastDigestAt = lastDigestAt is { } at ? BackupGuard.Timestamp(at) : null;
    }

    public int Id { get; private set; }
    public DateTimeOffset WatermarkAt { get; private set; }
    public DateTimeOffset? LastDigestAt { get; private set; }

    public void Advance(DateTimeOffset watermarkAt, DateTimeOffset digestedAt)
    {
        WatermarkAt = BackupGuard.Timestamp(watermarkAt);
        LastDigestAt = BackupGuard.Timestamp(digestedAt);
    }
}

public sealed class PlatformFailedRunDigestEntry
{
    private PlatformFailedRunDigestEntry() { }

    public PlatformFailedRunDigestEntry(Guid runId, BackupStatus terminalStatus, DateTimeOffset completedAt)
    {
        BackupGuard.Id(runId);
        RunId = runId;
        TerminalStatus = terminalStatus;
        CompletedAt = BackupGuard.Timestamp(completedAt);
    }

    public Guid RunId { get; private set; }
    public BackupStatus TerminalStatus { get; private set; }
    public DateTimeOffset CompletedAt { get; private set; }
}
