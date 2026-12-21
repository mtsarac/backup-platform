using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Notifications;
using Microsoft.Extensions.Logging;

namespace BackupPlatform.Api.Monitoring;

public sealed class PlatformAlertService(
    IPlatformAlertStore store,
    IPlatformStatusSnapshotSource status,
    MonitoringOptions options,
    TimeProvider time,
    ILogger<PlatformAlertService> logger)
{
    private static readonly TimeSpan CapWindow = TimeSpan.FromHours(1);
    private static readonly PlatformAlertKind[] CoveredKinds = [PlatformAlertKind.AreaCapacity, PlatformAlertKind.SilentAgents, PlatformAlertKind.CertificateExpiry];

    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var document = await status.CollectAsync(cancellationToken);
        var observations = PlatformAlertEvaluator.Evaluate(document.Areas, document.Agents.Silent, document.Certificates);
        var settings = await store.GetSettingsAsync(Defaults, cancellationToken);
        var now = time.GetUtcNow();
        var written = await store.InSessionAsync(async session =>
        {
            var emailReady = NotificationTransportRules.ReadEmail(await session.GetTransportAsync(NotificationTransports.Email)) is not null;
            var recipients = emailReady ? await session.ListAdministratorEmailsAsync() : [];
            var reminder = TimeSpan.FromHours(settings.ReminderHours);
            var count = 0;
            var counter = new CapCounter { Recent = await session.CountDeliveriesSinceAsync(PlatformAlertDelivery.EmailTransport, now - CapWindow) };
            foreach (var kind in CoveredKinds)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var observation in observations.Where(item => item.Kind == kind))
                {
                    if (!seen.Add(observation.Key)) continue;
                    var condition = await session.GetConditionAsync(observation.Key);
                    if (condition is null)
                    {
                        if (!observation.IsActive) continue;
                        condition = new PlatformAlertCondition(Guid.NewGuid(), observation.Key, observation.Kind, observation.SubjectKind,
                            observation.SubjectId, observation.Subject, now);
                        session.AddCondition(condition);
                    }
                    var delivered = observation.IsActive && observation.Severity >= NotificationSeverity.Critical && recipients.Count > 0;
                    var decision = observation.IsActive
                        ? condition.ObserveActive(observation, delivered, reminder, now)
                        : condition.ObserveResolved(settings.RecoveryNotificationsEnabled && recipients.Count > 0, now);
                    if (decision == PlatformAlertDecision.Recover)
                    {
                        count += await EnqueueAsync(session, settings, recipients, condition, decision, counter,
                            "Alert recovered", $"{condition.SubjectName} recovered.", NotificationSeverity.Info, now);
                    }
                    else if (decision is PlatformAlertDecision.Raise or PlatformAlertDecision.Remind)
                    {
                        count += await EnqueueAsync(session, settings, recipients, condition, decision, counter, observation.Title, observation.Body, observation.Severity, now);
                    }
                }
                var ended = (await session.ListActiveConditionsAsync(kind)).Where(condition => !seen.Contains(condition.Key)).ToList();
                foreach (var condition in ended)
                {
                    var recoveryAdmitted = settings.RecoveryNotificationsEnabled && recipients.Count > 0;
                    if (condition.ObserveResolved(recoveryAdmitted, now) != PlatformAlertDecision.Recover) continue;
                    count += await EnqueueAsync(session, settings, recipients, condition, PlatformAlertDecision.Recover, counter,
                        "Alert recovered", $"{condition.SubjectName} recovered.", NotificationSeverity.Info, now);
                }
            }
            return count;
        }, cancellationToken);
        return written;
    }

    public Task<int> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - options.ConditionRetention;
        return store.PruneAsync(cutoff, cutoff, cancellationToken);
    }

    public PlatformAlertSettingsDefaults Defaults => new(options.ReminderHours, options.AlertHourlyCap, options.RecoveryNotificationsEnabled);

    private async Task<int> EnqueueAsync(
        IPlatformAlertSession session, PlatformAlertSettings settings, IReadOnlyList<string> recipients, PlatformAlertCondition condition,
        PlatformAlertDecision decision, CapCounter counter, string title, string body, NotificationSeverity severity, DateTimeOffset now)
    {
        var eventKey = condition.EventKey(decision);
        var count = 0;
        foreach (var recipient in recipients)
        {
            var idempotencyKey = PlatformAlertDelivery.KeyOf(eventKey, recipient, PlatformAlertDelivery.EmailTransport);
            if (await session.DeliveryExistsAsync(idempotencyKey)) continue;
            var suppressed = counter.Recent >= settings.HourlyCap;
            if (suppressed) condition.RecordSuppressed();
            else counter.Recent++;
            session.AddDelivery(new PlatformAlertDelivery(Guid.NewGuid(), condition.Key, eventKey, recipient, PlatformAlertDelivery.EmailTransport,
                title, body, severity, now, suppressed ? "hourly_cap" : null));
            count++;
        }
        if (count == 0) logger.LogDebug("Alert event {EventKey} already has deliveries.", eventKey);
        return count;
    }

    private sealed class CapCounter
    {
        public int Recent { get; set; }
    }
}
