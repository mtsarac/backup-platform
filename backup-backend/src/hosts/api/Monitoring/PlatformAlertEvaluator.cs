using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Monitoring;

public static class PlatformAlertEvaluator
{
    public const string AreaSubjectKind = "storage_area";
    public const string AgentsSubjectKind = "agents";
    public const string CertificateSubjectKind = "certificate";
    public const string CertificateSubject = "Public HTTPS certificate";

    public static IReadOnlyList<PlatformAlertObservation> Evaluate(
        IReadOnlyList<SystemStatusArea> areas, int silentAgents, IReadOnlyList<SystemStatusCertificate> certificates)
    {
        var observations = new List<PlatformAlertObservation>(areas.Count + certificates.Count + 1);
        foreach (var area in areas)
        {
            var severity = area.State switch
            {
                StorageCapacityStatus.Critical or StorageCapacityStatus.CapacityUnavailable => NotificationSeverity.Critical,
                StorageCapacityStatus.Warning => NotificationSeverity.Warning,
                _ => (NotificationSeverity?)null
            };
            var title = area.State switch
            {
                StorageCapacityStatus.Critical => "Storage area is nearly full",
                StorageCapacityStatus.CapacityUnavailable => "Storage area is unavailable",
                StorageCapacityStatus.Warning => "Storage area is filling up",
                _ => "Storage area recovered"
            };
            var body = severity is null
                ? $"Storage area {area.Name} is available again."
                : $"Storage area {area.Name} is {area.State} with {area.Capacity.FreeBytes?.ToString() ?? "unknown"} bytes free of {area.Capacity.TotalBytes?.ToString() ?? "unknown"}.";
            observations.Add(new PlatformAlertObservation(
                $"area:{area.Id:D}:capacity", PlatformAlertKind.AreaCapacity, AreaSubjectKind, area.Id, area.Name,
                severity ?? NotificationSeverity.Info, severity is not null, title, body));
        }
        observations.Add(new PlatformAlertObservation(
            "agents:silent", PlatformAlertKind.SilentAgents, AgentsSubjectKind, null, "Agents",
            NotificationSeverity.Critical, silentAgents > 0,
            silentAgents > 0 ? "Agents have gone silent" : "Agents are reporting again",
            silentAgents > 0 ? $"{silentAgents} agents have not sent a heartbeat within the configured threshold." : "Every agent has sent a heartbeat within the configured threshold."));
        foreach (var certificate in certificates)
        {
            var severity = certificate.State switch
            {
                PublicHttpsCertificateStates.Expired => NotificationSeverity.Critical,
                PublicHttpsCertificateStates.Expiring or PublicHttpsCertificateStates.Unreachable or PublicHttpsCertificateStates.Unknown => NotificationSeverity.Warning,
                _ => (NotificationSeverity?)null
            };
            observations.Add(new PlatformAlertObservation(
                $"certificate:{certificate.Source}:expiry", PlatformAlertKind.CertificateExpiry, CertificateSubjectKind, null,
                CertificateSubject, severity ?? NotificationSeverity.Info, severity is not null,
                CertificateTitle(certificate), CertificateBody(certificate)));
        }
        return observations;
    }

    private static string CertificateTitle(SystemStatusCertificate certificate) => certificate.State switch
    {
        PublicHttpsCertificateStates.Expired => "Public HTTPS certificate has expired",
        PublicHttpsCertificateStates.Expiring => "Public HTTPS certificate is expiring",
        PublicHttpsCertificateStates.Unreachable => "Public HTTPS endpoint is unreachable",
        PublicHttpsCertificateStates.Unknown => "Public HTTPS certificate expiry is unknown",
        _ => "Public HTTPS certificate recovered"
    };

    private static string CertificateBody(SystemStatusCertificate certificate)
    {
        var expiry = certificate.ExpiresAt?.ToString("yyyy-MM-dd") ?? "an unknown date";
        return certificate.State switch
        {
            PublicHttpsCertificateStates.Expired => $"The certificate at {certificate.Subject} expired on {expiry}.",
            PublicHttpsCertificateStates.Expiring => $"The certificate at {certificate.Subject} expires on {expiry} with {certificate.DaysRemaining} days remaining and a {certificate.WarningDays} day warning threshold.",
            PublicHttpsCertificateStates.Unreachable => $"No usable certificate was received from {certificate.Subject} within the configured timeout.",
            PublicHttpsCertificateStates.Unknown => $"A certificate was received from {certificate.Subject} but its expiry could not be read.",
            _ => $"The certificate at {certificate.Subject} is valid until {expiry}."
        };
    }
}
