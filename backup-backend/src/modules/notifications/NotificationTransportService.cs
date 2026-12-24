using BackupPlatform.Domain.Notifications;
using BackupPlatform.SecretProviders.Abstractions;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Notifications;

public sealed class NotificationTransportService(INotificationStore store, ISecretStore secrets, NotificationOptions options, TimeProvider time, ILogger<NotificationTransportService> logger)
{
    public async Task<IReadOnlyList<NotificationTransportView>> ListAsync(CancellationToken cancellationToken) =>
    [
        await GetAsync(NotificationTransports.Email, cancellationToken),
        await GetAsync(NotificationTransports.Sms, cancellationToken),
        await GetAsync(NotificationTransports.Webhook, cancellationToken)
    ];

    public async Task<NotificationTransportView> GetAsync(string key, CancellationToken cancellationToken)
    {
        RequireKey(key);
        var settings = await store.GetTransportAsync(key, cancellationToken);
        return settings is null
            ? new NotificationTransportView(key, false, false, new Dictionary<string, string>(), false, null, null)
            : ToView(settings);
    }

    public async Task<NotificationResult<NotificationTransportView>> UpdateAsync(string key, TransportCommand command, NotificationActor actor, CancellationToken cancellationToken)
    {
        RequireKey(key);
        var values = key switch
        {
            NotificationTransports.Email => NotificationTransportRules.ValidateEmail(command.Values, command.Enabled),
            NotificationTransports.Sms => NotificationTransportRules.ValidateSms(command.Values, command.Enabled),
            _ => NotificationTransportRules.ValidateWebhook(command.Values, command.Enabled)
        };
        if (key != NotificationTransports.Email && values.TryGetValue("endpoint", out var endpoint) && !options.IsHttpsPortAllowed(new Uri(endpoint).Port))
            throw new InvalidNotificationException("endpoint", "port_not_allowed");
        var now = time.GetUtcNow();
        var result = await store.MutateTransportAsync(key, actor, settings =>
        {
            var addressKey = key == NotificationTransports.Email ? "host" : "endpoint";
            var previousAddress = settings.Configuration.GetValueOrDefault(addressKey);
            var changed = settings.Apply(command.Enabled, values, now);
            string? obsolete = null;
            var detached = false;
            if (!AddressEquals(key, previousAddress, settings.Configuration.GetValueOrDefault(addressKey)))
            {
                obsolete = settings.DetachSecret(now);
                detached = obsolete is not null;
            }
            if (settings.Configuration.GetValueOrDefault("authentication") == "none")
            {
                var removed = settings.DetachSecret(now);
                obsolete ??= removed;
                detached |= removed is not null;
            }
            if (command.Enabled && !NotificationTransportRules.IsConfigured(settings))
            {
                if (!detached) throw new InvalidNotificationException("enabled", "incomplete_configuration");
                settings.Apply(false, settings.Configuration, now);
            }
            return changed || obsolete is not null ? new TransportChange(NotificationAuditActions.TransportUpdated, obsolete) : null;
        }, cancellationToken, command.Version, command.CheckVersion);
        await DiscardAsync(result.ObsoleteSecret);
        return Respond(result);
    }

    public async Task<NotificationResult<NotificationTransportView>> SetSecretAsync(string key, string? value, NotificationActor actor, CancellationToken cancellationToken)
    {
        RequireKey(key);
        var addressKey = key == NotificationTransports.Email ? "host" : "endpoint";
        if ((await store.GetTransportAsync(key, cancellationToken))?.Configuration.GetValueOrDefault(addressKey) is null)
            throw new InvalidNotificationException(addressKey, "required");
        if (string.IsNullOrEmpty(value) || value.Length > 1024 || value.Any(char.IsControl)) throw new InvalidNotificationException("value", "invalid_value");
        var reference = $"nt-{key}-{Guid.NewGuid().ToString("N")[..16]}";
        await secrets.SetAsync(new SecretReference(reference), new SecretValue(value), cancellationToken);
        var now = time.GetUtcNow();
        TransportMutationResult result;
        try { result = await store.MutateTransportAsync(key, actor, settings => new TransportChange(NotificationAuditActions.TransportSecretRotated, settings.AttachSecret(reference, now)), cancellationToken); }
        catch { await DiscardAsync(reference); throw; }
        await DiscardAsync(result.ObsoleteSecret);
        return Respond(result);
    }

    public async Task<NotificationResult<NotificationTransportView>> ClearSecretAsync(string key, NotificationActor actor, CancellationToken cancellationToken)
    {
        RequireKey(key);
        var now = time.GetUtcNow();
        var result = await store.MutateTransportAsync(key, actor, settings =>
        {
            var previous = settings.DetachSecret(now);
            if (previous is null) return null;
            if (settings.Enabled && !NotificationTransportRules.IsConfigured(settings))
                settings.Apply(false, settings.Configuration, now);
            return new TransportChange(NotificationAuditActions.TransportSecretCleared, previous);
        }, cancellationToken);
        await DiscardAsync(result.ObsoleteSecret);
        return Respond(result);
    }

    private static void RequireKey(string key)
    {
        if (!NotificationTransports.IsValid(key)) throw new InvalidNotificationException("transport", "invalid_value");
    }

    private static bool AddressEquals(string key, string? first, string? second) =>
        key == NotificationTransports.Email
            ? string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
            : string.Equals(first, second, StringComparison.Ordinal);

    private static NotificationResult<NotificationTransportView> Respond(TransportMutationResult result) =>
        new(result.Outcome, result.Settings is null ? null : ToView(result.Settings));

    private static NotificationTransportView ToView(NotificationTransportSettings settings) =>
        new(settings.Key, settings.Enabled, NotificationTransportRules.IsConfigured(settings), settings.Configuration, settings.HasSecret, settings.SecretUpdatedAt, settings.UpdatedAt, settings.Version);

    private async Task DiscardAsync(string? reference)
    {
        if (reference is null) return;
        try { await secrets.DeleteAsync(new SecretReference(reference), CancellationToken.None); }
        catch (Exception exception) { logger.LogWarning("An unreferenced notification secret could not be deleted ({ExceptionType}).", exception.GetType().Name); }
    }
}
