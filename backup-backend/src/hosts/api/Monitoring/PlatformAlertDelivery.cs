using System.Text.Json;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Notifications;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Notifications.Senders;
using BackupPlatform.SecretProviders.Abstractions;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace BackupPlatform.Api.Monitoring;

public interface IPlatformAlertSender
{
    string Transport { get; }

    Task<SendOutcome> SendAsync(PlatformAlertDeliveryWork work, CancellationToken cancellationToken);
}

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

public sealed class PlatformAlertEmailSender(PlatformAlertMailer mailer) : IPlatformAlertSender
{
    public string Transport => PlatformAlertDelivery.EmailTransport;

    public Task<SendOutcome> SendAsync(PlatformAlertDeliveryWork work, CancellationToken cancellationToken) =>
        mailer.SendAsync(work, cancellationToken);
}

public sealed class PlatformAlertWebhookSender(
    NotificationHttpClient http, ISecretProvider secrets, TimeProvider time, INotificationStore store) : IPlatformAlertSender
{
    public string Transport => PlatformAlertDelivery.WebhookTransport;

    public async Task<SendOutcome> SendAsync(PlatformAlertDeliveryWork work, CancellationToken cancellationToken)
    {
        var settings = await store.GetTransportAsync(NotificationTransports.Webhook, cancellationToken);
        if (NotificationTransportRules.ReadWebhook(settings) is not { } webhook) return SendOutcome.Permanent("transport_unavailable");
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = work.DeliveryId,
            deliveryId = work.DeliveryId,
            tenantId = (Guid?)null,
            type = TypeOf(work.ConditionKey),
            phase = PhaseOf(work),
            severity = work.Severity.ToString().ToLowerInvariant(),
            occurredAt = work.CreatedAt,
            subject = new { kind = work.SubjectKind, id = work.SubjectId, name = work.SubjectName },
            facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["condition"] = Fact(work.ConditionKey),
                ["event"] = Fact(work.EventKey)
            },
            attempt = work.Attempt,
            title = work.Title,
            body = work.Body
        });
        return await WebhookDispatch.SendAsync(http, secrets, time, webhook.Endpoint, webhook.Authentication, settings!.SecretReference,
            work.DeliveryId, body, cancellationToken);
    }

    private static string PhaseOf(PlatformAlertDeliveryWork work) =>
        work.EventKey.EndsWith(".recovered", StringComparison.Ordinal) ? "recovered"
        : work.ConditionKey.StartsWith("transport:", StringComparison.Ordinal) ? "test"
        : "raised";

    private static string TypeOf(string conditionKey) =>
        conditionKey.StartsWith("area:", StringComparison.Ordinal) ? "storage_area_capacity"
        : conditionKey.StartsWith("agents:", StringComparison.Ordinal) ? "silent_agents"
        : conditionKey.StartsWith("certificate:", StringComparison.Ordinal) ? "certificate_expiry"
        : conditionKey.StartsWith("deletions:", StringComparison.Ordinal) ? "deletions_stopped"
        : conditionKey.StartsWith("transport:", StringComparison.Ordinal) ? "test"
        : conditionKey.StartsWith("runs:", StringComparison.Ordinal) ? "failed_run_digest"
        : "platform_alert";

    private static string Fact(string value) => value.Length <= 100 ? value : value[..100];
}

public sealed class PlatformAlertDeliveryProcessor(
    IPlatformAlertStore store, IEnumerable<IPlatformAlertSender> senders, MonitoringOptions options,
    ILogger<PlatformAlertDeliveryProcessor> logger)
{
    private const int BatchSize = 10;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, IPlatformAlertSender> _senders = senders.ToDictionary(sender => sender.Transport, StringComparer.Ordinal);

    public async Task<int> ProcessAsync(string owner, CancellationToken cancellationToken)
    {
        var counts = await Task.WhenAll(
            ProcessTransportAsync(owner, PlatformAlertDelivery.EmailTransport, cancellationToken),
            ProcessTransportAsync(owner, PlatformAlertDelivery.WebhookTransport, cancellationToken));
        return counts.Sum();
    }

    public async Task<int> ProcessTransportAsync(string owner, string transport, CancellationToken cancellationToken)
    {
        if (!_senders.ContainsKey(transport)) return 0;
        var now = await store.GetNowAsync(cancellationToken);
        var work = await store.ClaimDueAsync(owner, transport, now, BatchSize, Lease, options.DeliveryMaxAttempts, cancellationToken);
        if (work.Count == 0) return 0;
        var settings = await store.GetTransportAsync(transport, cancellationToken);
        var ready = transport switch
        {
            PlatformAlertDelivery.EmailTransport => NotificationTransportRules.ReadEmail(settings) is not null,
            PlatformAlertDelivery.WebhookTransport => NotificationTransportRules.ReadWebhook(settings) is not null,
            _ => false
        };
        var sender = _senders[transport];
        foreach (var item in work)
        {
            if (!ready)
            {
                await store.CompleteAsync(item.DeliveryId, owner, item.Attempt, NotificationDeliveryStatus.Cancelled, "transport_disabled", null, now, cancellationToken);
                continue;
            }
            SendOutcome outcome;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            try { outcome = await sender.SendAsync(item, timeout.Token).WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { outcome = SendOutcome.Transient("timeout"); }
            catch (Exception exception)
            {
                logger.LogWarning("Alert delivery {DeliveryId} failed unexpectedly ({ExceptionType}).", item.DeliveryId, exception.GetType().Name);
                outcome = SendOutcome.Transient("send_failed");
            }
            var completedAt = await store.GetNowAsync(cancellationToken);
            var (status, code, next) = outcome.Status switch
            {
                SendStatus.Sent => (NotificationDeliveryStatus.Sent, outcome.Code, (DateTimeOffset?)null),
                SendStatus.Retry when item.Attempt < options.DeliveryMaxAttempts => (NotificationDeliveryStatus.Pending, outcome.Code, completedAt + Backoff(item.Attempt)),
                _ => (NotificationDeliveryStatus.Failed, outcome.Code, (DateTimeOffset?)null)
            };
            if (!await store.CompleteAsync(item.DeliveryId, owner, item.Attempt, status, code, next, completedAt, cancellationToken))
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
