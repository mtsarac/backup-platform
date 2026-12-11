using System.Net.Sockets;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.SecretProviders.Abstractions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace BackupPlatform.Notifications.Senders;

public sealed class EmailNotificationSender(
    INotificationStore store, ISecretProvider secrets, NotificationNetworkGuard guard, IRecipientTokens tokens, NotificationOptions options, Action<SmtpClient>? configureClient = null) : INotificationSender
{
    private readonly SmtpRelay relay = new(guard, configureClient);


    public NotificationChannelKind Kind => NotificationChannelKind.Email;

    public async Task<SendOutcome> SendAsync(DeliveryWork work, CancellationToken cancellationToken)
    {
        if (work.Target is null || NotificationTargets.Normalize(NotificationChannelKind.Email, work.Target) is null) return SendOutcome.Permanent("invalid_recipient");
        if (options.PublicBaseUrl is null) return SendOutcome.Permanent("public_url_not_configured");
        var transport = await store.GetTransportAsync(NotificationTransports.Email, cancellationToken);
        if (NotificationTransportRules.ReadEmail(transport) is not { } settings) return SendOutcome.Permanent("transport_unavailable");
        string? password = null;
        if (settings.Username is not null)
        {
            try { password = (await secrets.ResolveAsync(new SecretReference(transport!.SecretReference!), cancellationToken)).Reveal(); }
            catch (SecretUnavailableException) { return SendOutcome.Permanent("secret_unavailable"); }
        }

        var language = NotificationLanguages.Default;
        var rendered = NotificationMessageFormatter.Render(work.Event, language);
        var fingerprint = RecipientLinks.Fingerprint(work.Target);
        string Token(RecipientAction action) => tokens.Issue(new RecipientClaim(work.TenantId, work.ChannelId, action, fingerprint));
        var unsubscribeToken = Token(RecipientAction.Unsubscribe);
        var unsubscribe = RecipientLinks.PageUrl(options, RecipientAction.Unsubscribe, unsubscribeToken);
        var text = work.Event.Type == NotificationEventTypes.RecipientVerification
            ? $"{rendered.Text}\n\n{NotificationMessageFormatter.ConfirmLine(language)}\n{RecipientLinks.PageUrl(options, RecipientAction.Confirm, Token(RecipientAction.Confirm))}" : rendered.Text;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName ?? NotificationMessageFormatter.Product, settings.FromAddress));
        message.To.Add(MailboxAddress.Parse(work.Target));
        message.Subject = rendered.Subject;
        message.MessageId = $"{work.DeliveryId:N}@{settings.FromAddress[(settings.FromAddress.LastIndexOf('@') + 1)..]}";
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Headers.Add("List-Unsubscribe", $"<{RecipientLinks.OneClickUrl(options, unsubscribeToken)}>");
        message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        message.Body = new TextPart("plain") { Text = $"{text}\n\n{NotificationMessageFormatter.UnsubscribeLine(language)}\n{unsubscribe}" };

        return await relay.SendAsync(settings, password, message, cancellationToken);
    }
}
