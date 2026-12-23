using BackupPlatform.Application.Monitoring;
using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Notifications;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Api.Monitoring;

public sealed class PlatformAlertService(
    IPlatformAlertStore store,
    IPlatformStatusSnapshotSource status,
    MonitoringOptions options,
    NotificationOptions notifications,
    TimeProvider time,
    ILogger<PlatformAlertService> logger)
{
    private static readonly TimeSpan CapWindow = TimeSpan.FromHours(1);
    private static readonly PlatformAlertKind[] CoveredKinds = [PlatformAlertKind.AreaCapacity, PlatformAlertKind.SilentAgents, PlatformAlertKind.CertificateExpiry];
    private static readonly TimeSpan CollectionTimeout = TimeSpan.FromSeconds(30);

    public async Task<int?> SweepAsync(CancellationToken cancellationToken)
    {
        var (acquired, written) = await store.TryInSessionAsync(async session =>
        {
            using var collection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            collection.CancelAfter(CollectionTimeout);
            var document = await status.CollectAsync(collection.Token);
            var observations = PlatformAlertEvaluator.Evaluate(document.Areas, document.Agents.Silent, document.Certificates);
            var settings = await store.GetSettingsAsync(Defaults, cancellationToken);
            var now = time.GetUtcNow();
            var deliveryNow = await session.GetNowAsync();
            var transports = await ResolveTransportsAsync(session);
            var counters = new Dictionary<string, CapCounter>(StringComparer.Ordinal);
            foreach (var transport in transports)
                counters[transport.Name] = new CapCounter { Recent = await session.CountDeliveriesSinceAsync(transport.Name, deliveryNow - CapWindow) };
            foreach (var key in new[] { PlatformAlertDelivery.EmailTransport, PlatformAlertDelivery.WebhookTransport })
                if (!transports.Any(transport => transport.Name == key))
                    await session.CancelPendingAsync(key, "transport_disabled", deliveryNow);
            var reminder = TimeSpan.FromHours(settings.ReminderHours);
            var count = 0;
            foreach (var kind in CoveredKinds)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var observation in observations.Where(item => item.Kind == kind))
                {
                    if (!seen.Add(observation.Key) || !observation.Readable) continue;
                    var condition = await session.GetConditionAsync(observation.Key);
                    if (condition is null)
                    {
                        if (!observation.IsActive) continue;
                        condition = new PlatformAlertCondition(Guid.NewGuid(), observation.Key, observation.Kind, observation.SubjectKind,
                            observation.SubjectId, observation.Subject, now);
                        session.AddCondition(condition);
                    }
                    var admitted = observation.Deliverable && transports.Any(transport => transport.Recipients.Count > 0);
                    var recoveryAdmitted = settings.RecoveryNotificationsEnabled && transports.Any(transport => transport.Recipients.Count > 0);
                    var decision = observation.IsActive
                        ? condition.ObserveActive(observation, admitted, reminder, now)
                        : condition.ObserveResolved(recoveryAdmitted, observation.Count, now);
                    if (decision == PlatformAlertDecision.Recover)
                    {
                        await session.CancelOutstandingAsync(condition.Key, condition.Activations, "condition_recovered", deliveryNow);
                        var delivered = await session.DeliveredDestinationsAsync(condition.Key, condition.Activations);
                        count += await EnqueueAsync(session, settings, DeliveredTransports(transports, delivered), counters, condition, decision,
                            "Alert recovered", $"{condition.SubjectName} recovered.", NotificationSeverity.Info, deliveryNow);
                    }
                    else if (decision is PlatformAlertDecision.Raise or PlatformAlertDecision.Remind)
                    {
                        count += await EnqueueAsync(session, settings, transports, counters, condition, decision, observation.Title, observation.Body, observation.Severity, deliveryNow);
                    }
                }
                var ended = (await session.ListActiveConditionsAsync(kind)).Where(condition => !seen.Contains(condition.Key)).ToList();
                foreach (var condition in ended)
                {
                    var recoveryAdmitted = settings.RecoveryNotificationsEnabled && transports.Any(transport => transport.Recipients.Count > 0);
                    if (condition.ObserveResolved(recoveryAdmitted, 0, now) != PlatformAlertDecision.Recover) continue;
                    await session.CancelOutstandingAsync(condition.Key, condition.Activations, "condition_recovered", deliveryNow);
                    var delivered = await session.DeliveredDestinationsAsync(condition.Key, condition.Activations);
                    count += await EnqueueAsync(session, settings, DeliveredTransports(transports, delivered), counters, condition, PlatformAlertDecision.Recover,
                        "Alert recovered", $"{condition.SubjectName} recovered.", NotificationSeverity.Info, deliveryNow);
                }
            }
            count += await DigestFailedRunsAsync(session, transports, now, deliveryNow);
            return count;
        }, 0, cancellationToken);
        return acquired ? written : null;
    }

    public Task<int> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - options.ConditionRetention;
        return store.PruneAsync(cutoff, cutoff, cancellationToken);
    }

    public PlatformAlertSettingsDefaults Defaults => new(options.ReminderHours, options.AlertHourlyCap, options.RecoveryNotificationsEnabled);

    private static IReadOnlyList<TransportTarget> DeliveredTransports(
        IReadOnlyList<TransportTarget> transports, IReadOnlySet<(string Transport, string Recipient)> delivered) =>
        transports
            .Select(transport => new TransportTarget(transport.Name,
                transport.Recipients.Where(recipient => delivered.Contains((transport.Name, recipient))).ToList()))
            .Where(transport => transport.Recipients.Count > 0)
            .ToList();

    private static async Task<IReadOnlyList<TransportTarget>> ResolveTransportsAsync(IPlatformAlertSession session)
    {
        var transports = new List<TransportTarget>(2);
        if (NotificationTransportRules.ReadEmail(await session.GetTransportAsync(NotificationTransports.Email)) is not null)
            transports.Add(new TransportTarget(PlatformAlertDelivery.EmailTransport, await session.ListAdministratorEmailsAsync()));
        if (NotificationTransportRules.ReadWebhook(await session.GetTransportAsync(NotificationTransports.Webhook)) is { } webhook)
            transports.Add(new TransportTarget(PlatformAlertDelivery.WebhookTransport,
                [WebhookRecipient(webhook.Endpoint)]));
        return transports;
    }

    private async Task<int> EnqueueAsync(
        IPlatformAlertSession session, PlatformAlertSettings settings, IReadOnlyList<TransportTarget> transports, IReadOnlyDictionary<string, CapCounter> counters,
        PlatformAlertCondition condition, PlatformAlertDecision decision, string title, string body, NotificationSeverity severity, DateTimeOffset now)
    {
        var eventKey = condition.EventKey(decision);
        var count = 0;
        foreach (var transport in transports)
        {
            var counter = counters[transport.Name];
            foreach (var recipient in transport.Recipients)
            {
                var idempotencyKey = PlatformAlertDelivery.KeyOf(eventKey, recipient, transport.Name);
                if (await session.DeliveryExistsAsync(idempotencyKey)) continue;
                var suppressed = counter.Recent >= settings.HourlyCap;
                if (suppressed) condition.RecordSuppressed();
                else counter.Recent++;
                session.AddDelivery(new PlatformAlertDelivery(Guid.NewGuid(), condition.Key, eventKey, recipient, transport.Name,
                    title, body, severity, now, suppressed ? "hourly_cap" : null));
                count++;
            }
        }
        if (count == 0) logger.LogDebug("Alert event {EventKey} has no new deliveries.", eventKey);
        return count;
    }

    private sealed record TransportTarget(string Name, IReadOnlyList<string> Recipients);

    private sealed class CapCounter
    {
        public int Recent { get; set; }
    }

    private static string WebhookRecipient(string endpoint)
    {
        var display = NotificationTargets.Display(NotificationChannelKind.Webhook, endpoint);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint)))[..8];
        var room = PlatformAlertDelivery.MaximumRecipientLength - hash.Length - 1;
        return (display.Length <= room ? display : display[..room]) + "#" + hash;
    }

    private async Task<int> DigestFailedRunsAsync(IPlatformAlertSession session, IReadOnlyList<TransportTarget> transports, DateTimeOffset now, DateTimeOffset deliveryNow)
    {
        var state = await session.GetFailedRunDigestStateAsync();
        if (state is null)
        {
            session.AddFailedRunDigestState(new PlatformFailedRunDigestState(now, null));
            return 0;
        }
        if (state.LastDigestAt is { } last && now - last < options.FailedRunDigestInterval) return 0;
        var since = state.WatermarkAt;
        var workspaces = await session.ListFailedRunDigestWorkspacesAsync(since);
        if (workspaces.Count == 0) return 0;
        var content = FailedRunDigest.Build(workspaces, await session.ListFailedRunDigestCausesAsync(since), options.FailedRunDigest.MaxRuns, notifications.PublicBaseUrl);
        if (content is null) return 0;
        var eventKey = $"{FailedRunDigest.ConditionKey}#{Guid.NewGuid():N}";
        var count = 0;
        foreach (var transport in transports)
        {
            foreach (var recipient in transport.Recipients)
            {
                if (await session.DeliveryExistsAsync(PlatformAlertDelivery.KeyOf(eventKey, recipient, transport.Name))) continue;
                session.AddDelivery(new PlatformAlertDelivery(Guid.NewGuid(), FailedRunDigest.ConditionKey, eventKey, recipient, transport.Name,
                    content.Title, content.Body, NotificationSeverity.Critical, deliveryNow));
                count++;
            }
        }
        if (count == 0) return 0;
        if (await session.RecordFailedRunsDigestedAsync(since) is { } newest)
            state.Advance(newest - FailedRunDigestPolicy.Overlap, now);
        return count;
    }
}
