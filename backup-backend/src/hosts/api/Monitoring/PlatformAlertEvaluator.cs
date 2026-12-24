using BackupPlatform.Application.Platform;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Domain.Notifications;
using BackupPlatform.Domain.Storage;
using BackupPlatform.Notifications;

namespace BackupPlatform.Api.Monitoring;

public static class PlatformAlertEvaluator
{
    public const string AreaSubjectKind = "storage_area";
    public const string AgentsSubjectKind = "agents";
    public const string CertificateSubjectKind = "certificate";

    private const string AreasPath = "/platform/storage/areas";
    private const string ComputersPath = "/platform/agents";
    private const string StoppedDeletionsPath = "/platform/tenants?stoppedDeletions=true";
    private const string CertificatesPath = "/platform?tab=certificates";
    private const string TransportsPath = "/platform/notification-transports";

    public static IReadOnlyList<PlatformAlertObservation> Evaluate(
        IReadOnlyList<SystemStatusArea> areas, int silentAgents, IReadOnlyList<SystemStatusCertificate> certificates, StoppedDeletionCounts stoppedDeletions,
        string? publicBaseUrl, NotificationLanguage language = NotificationLanguages.Default)
    {
        var tr = language == NotificationLanguage.Turkish;
        var observations = new List<PlatformAlertObservation>(areas.Count + certificates.Count + 2);
        foreach (var area in areas)
        {
            var key = $"area:{area.Id:D}:capacity";
            var severity = area.State switch
            {
                StorageCapacityStatus.Critical or StorageCapacityStatus.CapacityUnavailable => NotificationSeverity.Critical,
                StorageCapacityStatus.Warning => NotificationSeverity.Warning,
                _ => (NotificationSeverity?)null
            };
            var (title, body) = severity is null
                ? Recovered(PlatformAlertKind.AreaCapacity, key, area.Name, publicBaseUrl, language)
                : AreaText(area, publicBaseUrl, language);
            observations.Add(new PlatformAlertObservation(
                key, PlatformAlertKind.AreaCapacity, AreaSubjectKind, area.Id, Shorten(area.Name),
                severity ?? NotificationSeverity.Info, severity is not null, title, body, severity is null ? 0 : 1,
                severity is NotificationSeverity.Critical));
        }
        var silent = silentAgents > 0
            ? SilentText(silentAgents, publicBaseUrl, tr)
            : Recovered(PlatformAlertKind.SilentAgents, "agents:silent", "Agents", publicBaseUrl, language);
        observations.Add(new PlatformAlertObservation(
            "agents:silent", PlatformAlertKind.SilentAgents, AgentsSubjectKind, null, "Agents",
            NotificationSeverity.Critical, silentAgents > 0, silent.Title, silent.Body, silentAgents));
        var stopped = stoppedDeletions.Copies > 0
            ? StoppedText(stoppedDeletions, publicBaseUrl, tr)
            : Recovered(PlatformAlertKind.DeletionStopped, "deletions:stopped", "Stopped deletions", publicBaseUrl, language);
        observations.Add(new PlatformAlertObservation(
            "deletions:stopped", PlatformAlertKind.DeletionStopped, "deletions", null, "Stopped deletions",
            NotificationSeverity.Critical, stoppedDeletions.Copies > 0, stopped.Title, stopped.Body, stoppedDeletions.Copies));
        foreach (var certificate in certificates)
        {
            var key = $"certificate:{certificate.Source}:expiry";
            var severity = CertificateSeverity(certificate);
            var (title, body) = severity is null
                ? Recovered(PlatformAlertKind.CertificateExpiry, key, certificate.Subject, publicBaseUrl, language)
                : CertificateText(certificate, publicBaseUrl, tr);
            observations.Add(new PlatformAlertObservation(
                key, PlatformAlertKind.CertificateExpiry, CertificateSubjectKind, null,
                Shorten(certificate.Subject), severity ?? NotificationSeverity.Info, severity is not null,
                title, body, certificate.Count,
                Readable: certificate.Source != CertificateSources.Issuer || certificate.State != CertificateStates.Unknown));
        }
        return observations;
    }

    public static (string Title, string Body) Recovered(
        PlatformAlertKind kind, string key, string subject, string? publicBaseUrl, NotificationLanguage language = NotificationLanguages.Default)
    {
        var tr = language == NotificationLanguage.Turkish;
        var nothingToDo = tr ? "Bir şey yapmanız gerekmiyor." : "You do not need to do anything.";
        var name = NotificationMessageFormatter.Flatten(subject);
        var (title, happened, path, page) = kind switch
        {
            PlatformAlertKind.AreaCapacity => tr
                ? ($"Depolama alanı uyarısı sona erdi: {name}", $"\"{name}\" depolama alanı için verilen uyarı sona erdi.", AreasPath, "Durumu web konsolunda Depolama bölümündeki Alanlar sayfasında görebilirsiniz.")
                : ($"Storage area alert has ended: {name}", $"The alert for storage area \"{name}\" has ended.", AreasPath, "You can see the area in the web console under Storage, Areas."),
            PlatformAlertKind.SilentAgents => tr
                ? ("Yedekleme bilgisayarlarından yeniden haber alınıyor", "Tüm yedekleme bilgisayarlarından yeniden haber alınıyor.", ComputersPath, "Durumu web konsolunda Yedekleme bilgisayarları sayfasında görebilirsiniz.")
                : ("Backup computers are reporting again", "Every backup computer is reporting again.", ComputersPath, "You can see them in the web console under Backup computers."),
            PlatformAlertKind.DeletionStopped => tr
                ? ("Kopya silme işlemleri yeniden çalışıyor", "Silinmesi durmuş yedek kopyası kalmadı.", StoppedDeletionsPath, "Durumu web konsolunda Çalışma alanları sayfasında görebilirsiniz.")
                : ("Copy deletions are running again", "No copy deletion is stopped any more.", StoppedDeletionsPath, "You can see this in the web console under Workspaces."),
            PlatformAlertKind.CertificateExpiry => RecoveredCertificate(key, tr),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return (title, Where($"{happened} {nothingToDo} {page}", path, publicBaseUrl, tr));
    }

    public static (string Title, string Body) Test(string? publicBaseUrl, NotificationLanguage language = NotificationLanguages.Default)
    {
        var tr = language == NotificationLanguage.Turkish;
        return (tr ? "Deneme uyarısı" : "Test alert", Where(tr
            ? "Bu, yedekleme platformundan gönderilen bir deneme bildirimidir. Bunu alıyorsanız web kancası çalışıyor demektir ve bir şey yapmanız gerekmiyor. Ayarı web konsolunda Platform ayarları sayfasında görebilirsiniz."
            : "This is a test message from the backup platform. If you received it, the web hook works and you do not need to do anything. You can see the setting in the web console under Platform settings.",
            TransportsPath, publicBaseUrl, tr));
    }

    private static (string Title, string Happened, string Path, string Page) RecoveredCertificate(string key, bool tr)
    {
        var page = tr ? "Durumu web konsolunda Platform özeti sayfasındaki Sertifikalar bölümünde görebilirsiniz." : "You can see it in the web console under Platform overview, Certificates.";
        var (title, happened) = key.Split(':') is [_, var source, ..] ? source switch
        {
            CertificateSources.AgentMtls => tr
                ? ("Yedekleme bilgisayarı sertifikaları uyarısı sona erdi", "Yedekleme bilgisayarı sertifikaları için verilen uyarı sona erdi.")
                : ("Backup computer certificate alert has ended", "The alert for the backup computer certificates has ended."),
            CertificateSources.Issuer => tr
                ? ("İmzalayan sertifika uyarısı sona erdi", "Yedekleme bilgisayarı sertifikalarını imzalayan sertifika için verilen uyarı sona erdi.")
                : ("Signing certificate alert has ended", "The alert for the certificate that signs backup computer certificates has ended."),
            CertificateSources.Credential => tr
                ? ("Yedekleme bilgisayarı kimlik bilgisi uyarısı sona erdi", "Yedekleme bilgisayarlarının kimlik bilgileri için verilen uyarı sona erdi.")
                : ("Backup computer credential alert has ended", "The alert for the backup computer credentials has ended."),
            _ => tr
                ? ("HTTPS sertifikası uyarısı sona erdi", "Sunucunun HTTPS sertifikası için verilen uyarı sona erdi.")
                : ("HTTPS certificate alert has ended", "The alert for the server HTTPS certificate has ended.")
        } : throw new ArgumentException("Not a certificate alert key.", nameof(key));
        return (title, happened, CertificatesPath, page);
    }

    private static (string Title, string Body) AreaText(SystemStatusArea area, string? publicBaseUrl, NotificationLanguage language)
    {
        var tr = language == NotificationLanguage.Turkish;
        var name = NotificationMessageFormatter.Flatten(area.Name);
        var space = area.Capacity is { FreeBytes: { } free, TotalBytes: { } total }
            ? tr
                ? $" Toplam {NotificationMessageFormatter.Size(total, language)} alanın {NotificationMessageFormatter.Size(free, language)} kadarı boş."
                : $" {NotificationMessageFormatter.Size(free, language)} of {NotificationMessageFormatter.Size(total, language)} is free."
            : string.Empty;
        var (title, happened, todo) = area.State switch
        {
            StorageCapacityStatus.CapacityUnavailable => tr
                ? ($"Depolama alanına erişilemiyor: {name}", $"\"{name}\" depolama alanına erişilemiyor ve bu alana yedek yazılamayabilir.", "Diskin takılı olduğunu ve sunucunun klasörü okuyabildiğini kontrol edin.")
                : ($"Storage area is unavailable: {name}", $"Storage area \"{name}\" cannot be reached and backups may not be written to it.", "Check that the disk is mounted and the server can read the folder."),
            StorageCapacityStatus.Critical => tr
                ? ($"Depolama alanı neredeyse dolu: {name}", $"\"{name}\" depolama alanı neredeyse dolu.", "Hemen disk alanı ekleyin veya bazı çalışma alanlarını başka bir depolama alanına taşıyın.")
                : ($"Storage area is nearly full: {name}", $"Storage area \"{name}\" is nearly full.", "Add disk space or move some workspaces to another storage area now."),
            _ => tr
                ? ($"Depolama alanı doluyor: {name}", $"\"{name}\" depolama alanı doluyor.", "Disk alanı eklemeyi veya bazı çalışma alanlarını başka bir depolama alanına taşımayı planlayın.")
                : ($"Storage area is filling up: {name}", $"Storage area \"{name}\" is filling up.", "Plan to add disk space or move some workspaces to another storage area.")
        };
        var page = tr ? "Alanı web konsolunda Depolama bölümündeki Alanlar sayfasında görebilirsiniz." : "You can see the area in the web console under Storage, Areas.";
        return (title, Where($"{happened}{space} {todo} {page}", AreasPath, publicBaseUrl, tr));
    }

    private static (string Title, string Body) SilentText(int count, string? publicBaseUrl, bool tr) =>
        (tr ? "Yedekleme bilgisayarlarından haber alınamıyor" : "Backup computers are not reporting",
        Where(tr
            ? $"{count} yedekleme bilgisayarından haber alınamıyor ve bu bilgisayarlarda yedekleme çalışmayabilir. Bilgisayarların açık ve ağa bağlı olduğunu, yedekleme hizmetinin çalıştığını kontrol edin. Hangi bilgisayarlar olduğunu web konsolunda Yedekleme bilgisayarları sayfasında görebilirsiniz."
            : $"{(count == 1 ? "1 backup computer is" : $"{count} backup computers are")} not reporting, so backups there may not run. Check that the computers are on, connected to the network and running the backup service. You can see which ones in the web console under Backup computers.",
            ComputersPath, publicBaseUrl, tr));

    private static (string Title, string Body) StoppedText(StoppedDeletionCounts stopped, string? publicBaseUrl, bool tr)
    {
        var named = stopped.Customers.Take(3).ToList();
        var names = string.Join(", ", named.Select(customer => $"{NotificationMessageFormatter.Flatten(customer.Name)} ({customer.Copies})"));
        var extra = stopped.Tenants - named.Count;
        if (names.Length > 0 && extra > 0) names += tr ? $" ve {extra} çalışma alanı daha" : $" and {extra} more";
        var happened = tr
            ? $"{stopped.Tenants} çalışma alanında {stopped.Copies} yedek kopyasının silinmesi durdu{(names.Length == 0 ? "" : $": {names}")}. Bu kopyalar depolamada yer kaplamaya devam eder."
            : $"Deleting {stopped.Copies} backup {(stopped.Copies == 1 ? "copy" : "copies")} has stopped in {stopped.Tenants} {(stopped.Tenants == 1 ? "workspace" : "workspaces")}{(names.Length == 0 ? "" : $": {names}")}. These copies keep using storage.";
        var computerOwned = stopped.Copies - stopped.Retryable;
        var retry = stopped.Retryable == 0 ? ""
            : tr ? " İlgili çalışma alanını açıp silmeyi yeniden başlatın." : " Open each workspace and start the deletion again.";
        var computer = computerOwned == 0 ? ""
            : tr
                ? $" Bunların {computerOwned} tanesini yedekleme bilgisayarı siler ve buradan yeniden başlatılamaz. O bilgisayarın açık olduğunu ve depolamaya erişebildiğini kontrol edin."
                : $" {computerOwned} of them are deleted by the backup computer and cannot be started again here. Check that the computer is on and can reach its storage.";
        var page = tr ? " Çalışma alanlarını web konsolunda Çalışma alanları sayfasında görebilirsiniz." : " You can find the workspaces in the web console under Workspaces.";
        return (tr ? "Kopya silme işlemleri durdu" : "Copy deletions have stopped",
            Where($"{happened}{retry}{computer}{page}", StoppedDeletionsPath, publicBaseUrl, tr));
    }

    private static NotificationSeverity? CertificateSeverity(SystemStatusCertificate entry) => entry.State switch
    {
        CertificateStates.Expired or CertificateStates.Unusable => NotificationSeverity.Critical,
        CertificateStates.Expiring or CertificateStates.Unreachable => NotificationSeverity.Warning,
        CertificateStates.Unknown when entry.Source is CertificateSources.AgentMtls or PublicHttpsCertificateObserver.Source => NotificationSeverity.Warning,
        _ => null
    };

    private static (string Title, string Body) CertificateText(SystemStatusCertificate entry, string? publicBaseUrl, bool tr)
    {
        var expiry = entry.ExpiresAt?.ToString("yyyy-MM-dd") is { } date
            ? date
            : tr ? "bilinmeyen bir tarih" : "a date that is not known";
        var host = NotificationMessageFormatter.Flatten(entry.Subject);
        var (title, happened, todo) = entry.Source switch
        {
            CertificateSources.AgentMtls => entry.State switch
            {
                CertificateStates.Unknown => tr
                    ? ("Yedekleme bilgisayarı sertifikasının bitiş tarihi okunamıyor", "En az bir yedekleme bilgisayarı sertifikasının bitiş tarihi okunamıyor.", "Yedekleme bilgisayarlarını kontrol edin ve gerekiyorsa müşteriden bilgisayarı kendi çalışma alanında yeniden kaydetmesini isteyin.")
                    : ("Backup computer certificate expiry cannot be read", "The expiry date of at least one backup computer certificate cannot be read.", "Check the backup computers and, if needed, ask the customer to register a computer again in their workspace."),
                _ => tr
                    ? (entry.State == CertificateStates.Expired ? "Yedekleme bilgisayarı sertifikasının süresi doldu" : "Yedekleme bilgisayarı sertifikasının süresi dolmak üzere",
                        $"{entry.Count} yedekleme bilgisayarı sertifikasının süresi dolmuş veya {entry.WarningDays} gün içinde dolacak.",
                        "Bu bilgisayarların açık ve bağlı olduğunu kontrol edin. Sertifikası yenilenmeyen bilgisayar için müşteriden kendi çalışma alanında yeniden kayıt yapmasını isteyin.")
                    : (entry.State == CertificateStates.Expired ? "Backup computer certificate has expired" : "Backup computer certificate is about to expire",
                        $"{entry.Count} backup computer {(entry.Count == 1 ? "certificate has" : "certificates have")} expired or will expire within {entry.WarningDays} days.",
                        "Check that these computers are on and connected. If a certificate is not renewed, ask the customer to register that computer again in their workspace.")
            },
            CertificateSources.Issuer => entry.State == CertificateStates.Expired
                ? tr
                    ? ("İmzalayan sertifikanın süresi doldu", $"Yedekleme bilgisayarı sertifikalarını imzalayan sertifikanın süresi {expiry} tarihinde doldu.", "Bu iş web konsolundan yapılamaz. Sunucuyu yöneten kişi imzalayan sertifika dosyasını yenilemeli ve sunucuyu yeniden başlatmalı.")
                    : ("Signing certificate has expired", $"The certificate that signs backup computer certificates expired on {expiry}.", "This cannot be done in the web console. The person who runs the server must renew the signing certificate file and restart the server.")
                : tr
                    ? ("İmzalayan sertifikanın süresi dolmak üzere", $"Yedekleme bilgisayarı sertifikalarını imzalayan sertifikanın süresi {expiry} tarihinde dolacak ({entry.DaysRemaining} gün kaldı).", "Bu iş web konsolundan yapılamaz. Sunucuyu yöneten kişi süre dolmadan imzalayan sertifika dosyasını yenilemeli ve sunucuyu yeniden başlatmalı.")
                    : ("Signing certificate is about to expire", $"The certificate that signs backup computer certificates expires on {expiry} ({entry.DaysRemaining} days left).", "This cannot be done in the web console. The person who runs the server must renew the signing certificate file before then and restart the server."),
            CertificateSources.Credential => entry.State == CertificateStates.Expired
                ? tr
                    ? ("Yedekleme bilgisayarı kimlik bilgisinin süresi doldu", $"{entry.Count} yedekleme bilgisayarının kimlik bilgisinin süresi dolmuş, eksik veya iptal edilmiş. Bu bilgisayarlar yedekleme yapamaz.", "Müşteriden bu bilgisayarları kendi çalışma alanında yeniden kaydetmesini isteyin.")
                    : ("Backup computer credential has expired", $"{entry.Count} backup {(entry.Count == 1 ? "computer has" : "computers have")} an expired, missing or revoked credential and cannot back up.", "Ask the customer to register these computers again in their workspace.")
                : tr
                    ? ("Yedekleme bilgisayarı kimlik bilgisi eksik veya iptal edilmiş", $"{entry.Count} yedekleme bilgisayarının kimlik bilgisi eksik veya iptal edilmiş. Bu bilgisayarlar yedekleme yapamaz.", "Müşteriden bu bilgisayarları kendi çalışma alanında yeniden kaydetmesini isteyin.")
                    : ("Backup computer credential is missing or revoked", $"{entry.Count} backup {(entry.Count == 1 ? "computer has" : "computers have")} a missing or revoked credential and cannot back up.", "Ask the customer to register these computers again in their workspace."),
            _ => entry.State switch
            {
                CertificateStates.Expired => tr
                    ? ("HTTPS sertifikasının süresi doldu", $"Sunucunun HTTPS sertifikasının süresi {expiry} tarihinde doldu.", "Sunucunun HTTPS sertifikasını hemen yenileyin.")
                    : ("HTTPS certificate has expired", $"The server HTTPS certificate expired on {expiry}.", "Renew the server HTTPS certificate now."),
                CertificateStates.Expiring => tr
                    ? ("HTTPS sertifikasının süresi dolmak üzere", $"Sunucunun HTTPS sertifikasının süresi {expiry} tarihinde dolacak ({entry.DaysRemaining} gün kaldı).", "Süre dolmadan sertifikayı yenileyin.")
                    : ("HTTPS certificate is about to expire", $"The server HTTPS certificate expires on {expiry} ({entry.DaysRemaining} days left).", "Renew the certificate before then."),
                CertificateStates.Unreachable => tr
                    ? ("HTTPS sertifikası alınamıyor", $"{host} adresinden kullanılabilir bir HTTPS sertifikası alınamadı.", "Sunucunun açık olduğunu ve HTTPS ayarlarını kontrol edin.")
                    : ("HTTPS certificate cannot be reached", $"No usable HTTPS certificate was received from {host}.", "Check that the server is running and its HTTPS settings are correct."),
                _ => tr
                    ? ("HTTPS sertifikasının bitiş tarihi okunamıyor", $"{host} adresinden alınan sertifikanın bitiş tarihi okunamadı.", "Sunucunun HTTPS sertifikasını kontrol edin.")
                    : ("HTTPS certificate expiry cannot be read", $"The expiry date of the certificate from {host} cannot be read.", "Check the server HTTPS certificate.")
            }
        };
        var onComputers = entry.Source is CertificateSources.AgentMtls or CertificateSources.Credential;
        var (path, page) = onComputers
            ? (ComputersPath, tr ? "Bilgisayarları ve çalışma alanlarını web konsolunda Yedekleme bilgisayarları sayfasında görebilirsiniz." : "You can see the computers and their workspaces in the web console under Backup computers.")
            : (CertificatesPath, tr ? "Durumu web konsolunda Platform özeti sayfasındaki Sertifikalar bölümünde görebilirsiniz." : "You can see it in the web console under Platform overview, Certificates.");
        return (title, Where($"{happened} {todo} {page}", path, publicBaseUrl, tr));
    }

    private static string Where(string text, string path, string? publicBaseUrl, bool tr) =>
        publicBaseUrl is null ? text : $"{text} {(tr ? "Sayfayı açmak için" : "Open the page")}: {publicBaseUrl.TrimEnd('/')}{path}";

    private static string Shorten(string value) =>
        value.Length <= PlatformAlertCondition.MaximumSubjectLength
            ? value
            : value[..(PlatformAlertCondition.MaximumSubjectLength - 1)] + "…";
}
