using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Tenancy;

namespace BackupPlatform.Domain.Notifications;

public sealed class NotificationChannel : ITenantOwned
{
    public const int MaximumNameLength = 100;
    public const int MaximumTargetLength = 512;

    private NotificationChannel()
    {
        TenantId = null!;
        Name = null!;
        NormalizedName = null!;
        Target = null!;
        NormalizedTarget = null!;
    }

    public NotificationChannel(
        Guid id, TenantId tenantId, NotificationChannelKind kind, string name, string target, WebhookAuthentication authentication, DateTimeOffset now)
    {
        BackupGuard.Id(id);
        ArgumentNullException.ThrowIfNull(tenantId);
        if (!Enum.IsDefined(kind)) throw new ArgumentException("Unknown channel kind.", nameof(kind));
        Id = id;
        TenantId = tenantId;
        Kind = kind;
        (Name, NormalizedName) = Names(name);
        (Target, NormalizedTarget) = Targets(kind, target);
        Authentication = SanitizeAuthentication(kind, authentication);
        Enabled = true;
        CreatedAt = BackupGuard.Timestamp(now);
        UpdatedAt = CreatedAt;
    }

    public Guid Id { get; private set; }
    public TenantId TenantId { get; private set; }
    public NotificationChannelKind Kind { get; private set; }
    public string Name { get; private set; }
    public string NormalizedName { get; private set; }
    public string Target { get; private set; }
    public string NormalizedTarget { get; private set; }
    public WebhookAuthentication Authentication { get; private set; }
    public bool Enabled { get; private set; }
    public string? SecretReference { get; private set; }
    public DateTimeOffset? SecretUpdatedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasSecret => SecretReference is not null;

    public DateTimeOffset? RecipientVerifiedAt { get; private set; }
    public DateTimeOffset? UnsubscribedAt { get; private set; }

    public bool IsDeliverable => Enabled && (Kind != NotificationChannelKind.Email || RecipientVerifiedAt is not null);

    public bool AwaitsConfirmation => Kind == NotificationChannelKind.Email && RecipientVerifiedAt is null;

    public static (string Display, string Normalized) Names(string? name)
    {
        var display = name?.Trim();
        if (string.IsNullOrEmpty(display) || display.Length > MaximumNameLength || display.Any(char.IsControl))
            throw new ArgumentException("Invalid notification channel name.", nameof(name));
        return (display, NameKey.Of(display));
    }

    private static (string Target, string Normalized) Targets(NotificationChannelKind kind, string? target)
    {
        var value = target?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaximumTargetLength || value.Any(char.IsControl))
            throw new ArgumentException("Invalid notification target.", nameof(target));
        return (value, kind == NotificationChannelKind.Webhook ? value : value.ToLowerInvariant());
    }

    private static WebhookAuthentication SanitizeAuthentication(NotificationChannelKind kind, WebhookAuthentication authentication)
    {
        if (!Enum.IsDefined(authentication)) throw new ArgumentException("Unknown authentication.", nameof(authentication));
        return kind == NotificationChannelKind.Webhook ? authentication : WebhookAuthentication.None;
    }

    public bool Rename(string name, DateTimeOffset now)
    {
        var (display, normalized) = Names(name);
        if (Name == display) return false;
        (Name, NormalizedName) = (display, normalized);
        Touch(now);
        return true;
    }

    public bool Retarget(string target, DateTimeOffset now)
    {
        var (value, normalized) = Targets(Kind, target);
        if (Target == value) return false;
        (Target, NormalizedTarget) = (value, normalized);
        RecipientVerifiedAt = null;
        UnsubscribedAt = null;
        Touch(now);
        return true;
    }

    public bool ConfirmRecipient(DateTimeOffset now)
    {
        if (Kind != NotificationChannelKind.Email || RecipientVerifiedAt is not null || UnsubscribedAt is not null) return false;
        RecipientVerifiedAt = BackupGuard.Timestamp(now);
        Touch(now);
        return true;
    }

    public bool Unsubscribe(DateTimeOffset now)
    {
        if (Kind != NotificationChannelKind.Email || UnsubscribedAt is not null) return false;
        Enabled = false;
        UnsubscribedAt = BackupGuard.Timestamp(now);
        RecipientVerifiedAt = null;
        Touch(now);
        return true;
    }

    public string? ChangeAuthentication(WebhookAuthentication authentication, DateTimeOffset now, out bool changed)
    {
        if (Kind != NotificationChannelKind.Webhook && authentication != WebhookAuthentication.None)
            throw new ArgumentException("Only webhooks authenticate.", nameof(authentication));
        if (!Enum.IsDefined(authentication)) throw new ArgumentException("Unknown authentication.", nameof(authentication));
        changed = Authentication != authentication;
        if (!changed) return null;
        Authentication = authentication;
        var previous = authentication == WebhookAuthentication.None ? DetachSecretCore() : null;
        Touch(now);
        return previous;
    }

    public bool SetEnabled(bool enabled, DateTimeOffset now)
    {
        if (Enabled == enabled) return false;
        Enabled = enabled;
        if (enabled) UnsubscribedAt = null;
        Touch(now);
        return true;
    }

    public string? AttachSecret(string reference, DateTimeOffset now)
    {
        BackupGuard.Reference(reference);
        if (Authentication == WebhookAuthentication.None) throw new InvalidOperationException("The channel does not use a secret.");
        var previous = SecretReference;
        SecretReference = reference;
        SecretUpdatedAt = BackupGuard.Timestamp(now);
        Touch(now);
        return previous;
    }

    public string? DetachSecret(DateTimeOffset now)
    {
        var previous = DetachSecretCore();
        if (previous is not null) Touch(now);
        return previous;
    }

    private string? DetachSecretCore()
    {
        var previous = SecretReference;
        SecretReference = null;
        SecretUpdatedAt = null;
        return previous;
    }

    private void Touch(DateTimeOffset now) => UpdatedAt = BackupGuard.Timestamp(now);
}
