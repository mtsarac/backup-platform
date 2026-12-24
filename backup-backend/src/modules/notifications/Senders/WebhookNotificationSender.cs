using System.Text.Json;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.SecretProviders.Abstractions;

namespace BackupPlatform.Notifications.Senders;

public sealed class WebhookNotificationSender(NotificationHttpClient http, ISecretProvider secrets, TimeProvider time) : INotificationSender
{
    public NotificationChannelKind Kind => NotificationChannelKind.Webhook;

    public async Task<SendOutcome> SendAsync(DeliveryWork work, CancellationToken cancellationToken)
    {
        if (work.Target is null) return SendOutcome.Permanent("invalid_endpoint");
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = work.Event.Id,
            deliveryId = work.DeliveryId,
            tenantId = work.TenantId.Value,
            type = work.Event.Type,
            phase = work.Event.Phase.ToString().ToLowerInvariant(),
            severity = work.Event.Severity.ToString().ToLowerInvariant(),
            occurredAt = work.Event.OccurredAt,
            subject = new { kind = work.Event.SubjectKind, id = work.Event.SubjectId, name = NotificationMessageFormatter.Flatten(work.Event.SubjectName) },
            facts = work.Event.Facts,
            attempt = work.Attempt
        });
        return await WebhookDispatch.SendAsync(http, secrets, time, work.Target, work.Authentication, work.SecretReference, work.DeliveryId, body, cancellationToken);
    }
}
