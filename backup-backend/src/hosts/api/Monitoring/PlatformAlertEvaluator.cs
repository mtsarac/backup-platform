using BackupPlatform.Application.Platform;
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
        IReadOnlyList<SystemStatusArea> areas, int silentAgents, IReadOnlyList<SystemStatusCertificate> certificates, StoppedDeletionCounts stoppedDeletions)
    {
        var observations = new List<PlatformAlertObservation>(areas.Count + certificates.Count + 2);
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
                $"area:{area.Id:D}:capacity", PlatformAlertKind.AreaCapacity, AreaSubjectKind, area.Id, Shorten(area.Name),
                severity ?? NotificationSeverity.Info, severity is not null, title, body, severity is null ? 0 : 1,
                severity is NotificationSeverity.Critical));
        }
        observations.Add(new PlatformAlertObservation(
            "agents:silent", PlatformAlertKind.SilentAgents, AgentsSubjectKind, null, "Agents",
            NotificationSeverity.Critical, silentAgents > 0,
            silentAgents > 0 ? "Agents have gone silent" : "Agents are reporting again",
            silentAgents > 0 ? $"{silentAgents} agents have not sent a heartbeat within the configured threshold." : "Every agent has sent a heartbeat within the configured threshold.",
            silentAgents));
        var named = stoppedDeletions.Customers.Take(3).ToList();
        var names = string.Join(", ", named.Select(customer => $"{customer.Name} ({customer.Copies})"));
        var extra = stoppedDeletions.Tenants - named.Count;
        var agentOwned = stoppedDeletions.Copies - stoppedDeletions.Retryable;
        var ending = (stoppedDeletions.Retryable > 0 ? " An administrator needs to start them again." : "")
            + (agentOwned > 0 ? $" {agentOwned} of them are deleted by the backup computer and cannot be started again here." : "");
        var stoppedBody = stoppedDeletions.Copies == 0
            ? "No copy deletion is stopped."
            : names.Length == 0
                ? $"{stoppedDeletions.Copies} copies in {stoppedDeletions.Tenants} workspaces have stopped deleting.{ending}"
                : $"{stoppedDeletions.Copies} copies in {stoppedDeletions.Tenants} workspaces have stopped deleting: {names}{(extra > 0 ? $" and {extra} more" : "")}.{ending}";
        observations.Add(new PlatformAlertObservation(
            "deletions:stopped", PlatformAlertKind.DeletionStopped, "deletions", null, "Stopped deletions",
            NotificationSeverity.Critical, stoppedDeletions.Copies > 0,
            stoppedDeletions.Copies > 0 ? "Copy deletions have stopped" : "Copy deletions are running again",
            stoppedBody,
            stoppedDeletions.Copies));
        foreach (var certificate in certificates)
        {
            var severity = CertificateSeverity(certificate);
            observations.Add(new PlatformAlertObservation(
                $"certificate:{certificate.Source}:expiry", PlatformAlertKind.CertificateExpiry, CertificateSubjectKind, null,
                Shorten(certificate.Subject), severity ?? NotificationSeverity.Info, severity is not null,
                CertificateTitle(certificate), CertificateBody(certificate), certificate.Count,
                Readable: certificate.Source != CertificateSources.Issuer || certificate.State != CertificateStates.Unknown));
        }
        return observations;
    }

    private static NotificationSeverity? CertificateSeverity(SystemStatusCertificate entry) => entry.State switch
    {
        CertificateStates.Expired or CertificateStates.Unusable => NotificationSeverity.Critical,
        CertificateStates.Expiring or CertificateStates.Unreachable => NotificationSeverity.Warning,
        CertificateStates.Unknown when entry.Source is CertificateSources.AgentMtls or PublicHttpsCertificateObserver.Source => NotificationSeverity.Warning,
        _ => null
    };

    private static string CertificateTitle(SystemStatusCertificate entry) =>
        entry.Source == CertificateSources.Credential ? CredentialTitle(entry.State) : entry.State switch
        {
            CertificateStates.Expired => $"{SourceName(entry.Source)} certificate has expired",
            CertificateStates.Expiring => $"{SourceName(entry.Source)} certificate is expiring",
            CertificateStates.Unreachable => $"{SourceName(entry.Source)} certificate is unreachable",
            CertificateStates.Unknown => $"{SourceName(entry.Source)} certificate expiry is unknown",
            _ => $"{SourceName(entry.Source)} certificate recovered"
        };

    private static string CredentialTitle(string state) => state switch
    {
        CertificateStates.Expired => "Agent credential secret has expired",
        CertificateStates.Unusable => "Agent credential is missing or revoked",
        CertificateStates.Unknown => "Agent credential secret expiry is unknown",
        _ => "Agent credential secret recovered"
    };

    private static string CertificateBody(SystemStatusCertificate entry)
    {
        var expiry = entry.ExpiresAt?.ToString("yyyy-MM-dd") ?? "an unknown date";
        var body = entry.Source switch
        {
            CertificateSources.AgentMtls => entry.State switch
            {
                CertificateStates.Expired or CertificateStates.Expiring =>
                    $"{entry.Count} agent certificates are expired or within the {entry.WarningDays} day warning window.",
                CertificateStates.Unknown => "The expiry of at least one agent certificate is unknown.",
                _ => entry.ExpiresAt is null ? "No agent certificate expiry is recorded." : $"Every agent certificate is valid until at least {expiry}."
            },
            CertificateSources.Issuer => entry.State switch
            {
                CertificateStates.Expired => $"The agent mTLS issuer certificate expired on {expiry}.",
                CertificateStates.Expiring => $"The agent mTLS issuer certificate expires on {expiry} with {entry.DaysRemaining} days remaining and a {entry.WarningDays} day warning threshold.",
                CertificateStates.Unknown => "The agent mTLS issuer is not loaded.",
                _ => $"The agent mTLS issuer certificate is valid until {expiry}."
            },
            CertificateSources.Credential => entry.State switch
            {
                CertificateStates.Expired => $"{entry.Count} agent computers have an expired credential secret.",
                CertificateStates.Unusable => $"{entry.Count} agent computers have a missing or revoked credential.",
                CertificateStates.Unknown => "No pending agent credential secret expiry is recorded.",
                _ => $"The next agent credential secret expires on {expiry}."
            },
            _ => entry.State switch
            {
                CertificateStates.Expired => $"The public HTTPS certificate expired on {expiry}.",
                CertificateStates.Expiring => $"The public HTTPS certificate expires on {expiry} with {entry.DaysRemaining} days remaining and a {entry.WarningDays} day warning threshold.",
                CertificateStates.Unreachable => $"No usable certificate was received from {entry.Subject} within the configured timeout.",
                CertificateStates.Unknown => $"A certificate was received from {entry.Subject} but its expiry could not be read.",
                _ => $"The public HTTPS certificate is valid until {expiry}."
            }
        };
        return entry.Source == CertificateSources.AgentMtls && entry.Detail is not null ? $"{body} {entry.Detail}" : body;
    }

    private static string Shorten(string value) =>
        value.Length <= PlatformAlertCondition.MaximumSubjectLength
            ? value
            : value[..(PlatformAlertCondition.MaximumSubjectLength - 1)] + "…";

    private static string SourceName(string source) => source switch
    {
        CertificateSources.AgentMtls => "Agent mTLS",
        CertificateSources.Issuer => "Agent mTLS issuer",
        _ => "Public HTTPS"
    };
}
