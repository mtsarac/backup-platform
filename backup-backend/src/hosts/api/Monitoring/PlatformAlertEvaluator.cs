using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.Api.Monitoring;

public static class PlatformAlertEvaluator
{
    public const string AreaSubjectKind = "storage_area";
    public const string AgentsSubjectKind = "agents";
    public const string CertificateSubjectKind = "certificate";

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
            var severity = CertificateSeverity(certificate);
            observations.Add(new PlatformAlertObservation(
                $"certificate:{certificate.Source}:expiry", PlatformAlertKind.CertificateExpiry, CertificateSubjectKind, null,
                certificate.Subject, severity ?? NotificationSeverity.Info, severity is not null,
                CertificateTitle(certificate), CertificateBody(certificate)));
        }
        return observations;
    }

    private static NotificationSeverity? CertificateSeverity(SystemStatusCertificate certificate) => certificate.State switch
    {
        CertificateStates.Expired => NotificationSeverity.Critical,
        CertificateStates.Expiring or CertificateStates.Unreachable => NotificationSeverity.Warning,
        CertificateStates.Unknown when certificate.Source is CertificateSources.AgentMtls or PublicHttpsCertificateObserver.Source => NotificationSeverity.Warning,
        _ => null
    };

    private static string CertificateTitle(SystemStatusCertificate certificate) => certificate.State switch
    {
        CertificateStates.Expired => $"{SourceName(certificate.Source)} certificate has expired",
        CertificateStates.Expiring => $"{SourceName(certificate.Source)} certificate is expiring",
        CertificateStates.Unreachable => $"{SourceName(certificate.Source)} endpoint is unreachable",
        CertificateStates.Unknown => $"{SourceName(certificate.Source)} certificate expiry is unknown",
        _ => $"{SourceName(certificate.Source)} certificate recovered"
    };

    private static string CertificateBody(SystemStatusCertificate certificate)
    {
        var expiry = certificate.ExpiresAt?.ToString("yyyy-MM-dd") ?? "an unknown date";
        return certificate.State switch
        {
            CertificateStates.Expired => $"The certificate for {certificate.Subject} expired on {expiry}.",
            CertificateStates.Expiring => $"The certificate for {certificate.Subject} expires on {expiry} with {certificate.DaysRemaining} days remaining and a {certificate.WarningDays} day warning threshold.",
            CertificateStates.Unreachable => $"No usable certificate was received from {certificate.Subject} within the configured timeout.",
            CertificateStates.Unknown => $"The expiry of the certificate for {certificate.Subject} is unknown.",
            _ => $"The certificate for {certificate.Subject} is valid until {expiry}."
        };
    }

    private static string SourceName(string source) => source switch
    {
        CertificateSources.AgentMtls => "Agent mTLS",
        CertificateSources.Issuer => "Agent mTLS issuer",
        CertificateSources.Credential => "Agent credential secret",
        _ => "Public HTTPS"
    };
}
