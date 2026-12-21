using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Notifications;
using BackupPlatform.Notifications.Senders;
using BackupPlatform.SecretProviders.Abstractions;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace BackupPlatform.Api.Monitoring;

public sealed class PlatformAlertMailer(
    INotificationStore store, ISecretProvider secrets, NotificationNetworkGuard guard, Action<SmtpClient>? configureClient = null)
{
    private readonly SmtpRelay relay = new(guard, configureClient);

    public async Task<SendOutcome> SendAsync(PlatformAlertDeliveryWork work, CancellationToken cancellationToken)
    {
        var transport = await store.GetTransportAsync(NotificationTransports.Email, cancellationToken);
        if (NotificationTransportRules.ReadEmail(transport) is not { } settings) return SendOutcome.Permanent("transport_unavailable");
        string? password = null;
        if (settings.Username is not null)
        {
            try { password = (await secrets.ResolveAsync(new SecretReference(transport!.SecretReference!), cancellationToken)).Reveal(); }
            catch (SecretUnavailableException) { return SendOutcome.Permanent("secret_unavailable"); }
        }
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName ?? NotificationMessageFormatter.Product, settings.FromAddress));
        message.To.Add(MailboxAddress.Parse(work.Recipient));
        message.Subject = $"{NotificationMessageFormatter.Product}: {work.Title}";
        message.MessageId = $"{work.DeliveryId:N}@{settings.FromAddress[(settings.FromAddress.LastIndexOf('@') + 1)..]}";
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Body = new TextPart("plain") { Text = work.Body };
        return await relay.SendAsync(settings, password, message, cancellationToken);
    }
}

public sealed class PlatformAlertDeliveryProcessor(
    IPlatformAlertStore store, PlatformAlertMailer mailer, MonitoringOptions options, TimeProvider time, ILogger<PlatformAlertDeliveryProcessor> logger)
{
    private const int BatchSize = 10;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    public async Task<int> ProcessAsync(string owner, CancellationToken cancellationToken)
    {
        var work = await store.ClaimDueAsync(owner, time.GetUtcNow(), BatchSize, Lease, options.DeliveryMaxAttempts, cancellationToken);
        foreach (var item in work)
        {
            SendOutcome outcome;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            try { outcome = await mailer.SendAsync(item, timeout.Token).WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { outcome = SendOutcome.Transient("timeout"); }
            catch (Exception exception)
            {
                logger.LogWarning("Alert delivery {DeliveryId} failed unexpectedly ({ExceptionType}).", item.DeliveryId, exception.GetType().Name);
                outcome = SendOutcome.Transient("send_failed");
            }
            var now = time.GetUtcNow();
            var (status, code, next) = outcome.Status switch
            {
                SendStatus.Sent => (NotificationDeliveryStatus.Sent, outcome.Code, (DateTimeOffset?)null),
                SendStatus.Retry when item.Attempt < options.DeliveryMaxAttempts => (NotificationDeliveryStatus.Pending, outcome.Code, now + Backoff(item.Attempt)),
                _ => (NotificationDeliveryStatus.Failed, outcome.Code, (DateTimeOffset?)null)
            };
            if (!await store.CompleteAsync(item.DeliveryId, owner, status, code, next, now, cancellationToken))
                logger.LogWarning("Alert delivery {DeliveryId} lost its lease before the result was recorded.", item.DeliveryId);
        }
        return work.Count;
    }

    internal TimeSpan Backoff(int attempt)
    {
        var seconds = Math.Min(options.DeliveryRetryBase.TotalSeconds * Math.Pow(2, Math.Max(0, attempt - 1)), options.DeliveryRetryMax.TotalSeconds);
        return TimeSpan.FromSeconds(seconds * (0.8 + Random.Shared.NextDouble() * 0.4));
    }
}
