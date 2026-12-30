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
        string? publicBaseUrl)
    {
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
                ? Recovered(PlatformAlertKind.AreaCapacity, key, area.Name, publicBaseUrl)
                : AreaText(area, publicBaseUrl);
            observations.Add(new PlatformAlertObservation(
                key, PlatformAlertKind.AreaCapacity, AreaSubjectKind, area.Id, Shorten(area.Name),
                severity ?? NotificationSeverity.Info, severity is not null, title, body, severity is null ? 0 : 1,
                severity is NotificationSeverity.Critical));
        }
        var silent = silentAgents > 0
            ? SilentText(silentAgents, publicBaseUrl)
            : Recovered(PlatformAlertKind.SilentAgents, "agents:silent", "Agents", publicBaseUrl);
        observations.Add(new PlatformAlertObservation(
            "agents:silent", PlatformAlertKind.SilentAgents, AgentsSubjectKind, null, "Agents",
            NotificationSeverity.Critical, silentAgents > 0, silent.Title, silent.Body, silentAgents));
        var stopped = stoppedDeletions.Copies > 0
            ? StoppedText(stoppedDeletions, publicBaseUrl)
            : Recovered(PlatformAlertKind.DeletionStopped, "deletions:stopped", "Stopped deletions", publicBaseUrl);
        observations.Add(new PlatformAlertObservation(
            "deletions:stopped", PlatformAlertKind.DeletionStopped, "deletions", null, "Stopped deletions",
            NotificationSeverity.Critical, stoppedDeletions.Copies > 0, stopped.Title, stopped.Body, stoppedDeletions.Copies));
        foreach (var certificate in certificates)
        {
            var key = $"certificate:{certificate.Source}:expiry";
            var severity = CertificateSeverity(certificate);
            var (title, body) = severity is null
                ? Recovered(PlatformAlertKind.CertificateExpiry, key, certificate.Subject, publicBaseUrl)
                : CertificateText(certificate, publicBaseUrl);
            observations.Add(new PlatformAlertObservation(
                key, PlatformAlertKind.CertificateExpiry, CertificateSubjectKind, null,
                Shorten(certificate.Subject), severity ?? NotificationSeverity.Info, severity is not null,
                title, body, certificate.Count,
                Readable: certificate.Source != CertificateSources.Issuer || certificate.State != CertificateStates.Unknown));
        }
        return observations;
    }

    public static (string Title, string Body) Recovered(
        PlatformAlertKind kind, string key, string subject, string? publicBaseUrl)
    {
        const string nothingToDo = "Bir şey yapmanız gerekmiyor.";
        var name = NotificationMessageFormatter.Flatten(subject);
        var (title, happened, path, page) = kind switch
        {
            PlatformAlertKind.AreaCapacity => ($"Depolama alanı uyarısı sona erdi: {name}", $"\"{name}\" depolama alanı için verilen uyarı sona erdi.", AreasPath, "Durumu web konsolunda Depolama bölümündeki Alanlar sayfasında görebilirsiniz."),
            PlatformAlertKind.SilentAgents => ("Yedekleme bilgisayarlarından yeniden haber alınıyor", "Tüm yedekleme bilgisayarlarından yeniden haber alınıyor.", ComputersPath, "Durumu web konsolunda Yedekleme bilgisayarları sayfasında görebilirsiniz."),
            PlatformAlertKind.DeletionStopped => ("Kopya silme işlemleri yeniden çalışıyor", "Silinmesi durmuş yedek kopyası kalmadı.", StoppedDeletionsPath, "Durumu web konsolunda Çalışma alanları sayfasında görebilirsiniz."),
            PlatformAlertKind.CertificateExpiry => RecoveredCertificate(key),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return (title, Where($"{happened} {nothingToDo} {page}", path, publicBaseUrl));
    }

    public static (string Title, string Body) Test(string? publicBaseUrl) => ("Deneme uyarısı",
        Where("Bu, yedekleme platformundan gönderilen bir deneme bildirimidir. Bunu alıyorsanız web kancası çalışıyor demektir ve bir şey yapmanız gerekmiyor. Ayarı web konsolunda Platform ayarları sayfasında görebilirsiniz.",
            TransportsPath, publicBaseUrl));

    private static (string Title, string Happened, string Path, string Page) RecoveredCertificate(string key)
    {
        const string page = "Durumu web konsolunda Platform özeti sayfasındaki Sertifikalar bölümünde görebilirsiniz.";
        var (title, happened) = key.Split(':') is [_, var source, ..] ? source switch
        {
            CertificateSources.AgentMtls => ("Yedekleme bilgisayarı sertifikaları uyarısı sona erdi", "Yedekleme bilgisayarı sertifikaları için verilen uyarı sona erdi."),
            CertificateSources.Issuer => ("İmzalayan sertifika uyarısı sona erdi", "Yedekleme bilgisayarı sertifikalarını imzalayan sertifika için verilen uyarı sona erdi."),
            CertificateSources.Credential => ("Yedekleme bilgisayarı kimlik bilgisi uyarısı sona erdi", "Yedekleme bilgisayarlarının kimlik bilgileri için verilen uyarı sona erdi."),
            _ => ("HTTPS sertifikası uyarısı sona erdi", "Sunucunun HTTPS sertifikası için verilen uyarı sona erdi.")
        } : throw new ArgumentException("Not a certificate alert key.", nameof(key));
        return (title, happened, CertificatesPath, page);
    }

    private static (string Title, string Body) AreaText(SystemStatusArea area, string? publicBaseUrl)
    {
        var name = NotificationMessageFormatter.Flatten(area.Name);
        var space = area.Capacity is { FreeBytes: { } free, TotalBytes: { } total }
            ? $" Toplam {NotificationMessageFormatter.Size(total)} alanın {NotificationMessageFormatter.Size(free)} kadarı boş."
            : string.Empty;
        var (title, happened, todo) = area.State switch
        {
            StorageCapacityStatus.CapacityUnavailable => ($"Depolama alanına erişilemiyor: {name}", $"\"{name}\" depolama alanına erişilemiyor ve bu alana yedek yazılamayabilir.", "Diskin takılı olduğunu ve sunucunun klasörü okuyabildiğini kontrol edin."),
            StorageCapacityStatus.Critical => ($"Depolama alanı neredeyse dolu: {name}", $"\"{name}\" depolama alanı neredeyse dolu.", "Hemen disk alanı ekleyin veya bazı çalışma alanlarını başka bir depolama alanına taşıyın."),
            _ => ($"Depolama alanı doluyor: {name}", $"\"{name}\" depolama alanı doluyor.", "Disk alanı eklemeyi veya bazı çalışma alanlarını başka bir depolama alanına taşımayı planlayın.")
        };
        const string page = "Alanı web konsolunda Depolama bölümündeki Alanlar sayfasında görebilirsiniz.";
        return (title, Where($"{happened}{space} {todo} {page}", AreasPath, publicBaseUrl));
    }

    private static (string Title, string Body) SilentText(int count, string? publicBaseUrl) =>
        ("Yedekleme bilgisayarlarından haber alınamıyor",
        Where($"{count} yedekleme bilgisayarından haber alınamıyor ve bu bilgisayarlarda yedekleme çalışmayabilir. Bilgisayarların açık ve ağa bağlı olduğunu, yedekleme hizmetinin çalıştığını kontrol edin. Hangi bilgisayarlar olduğunu web konsolunda Yedekleme bilgisayarları sayfasında görebilirsiniz.",
            ComputersPath, publicBaseUrl));

    private static (string Title, string Body) StoppedText(StoppedDeletionCounts stopped, string? publicBaseUrl)
    {
        var named = stopped.Customers.Take(3).ToList();
        var names = string.Join(", ", named.Select(customer => $"{NotificationMessageFormatter.Flatten(customer.Name)} ({customer.Copies})"));
        var extra = stopped.Tenants - named.Count;
        if (names.Length > 0 && extra > 0) names += $" ve {extra} çalışma alanı daha";
        var happened = $"{stopped.Tenants} çalışma alanında {stopped.Copies} yedek kopyasının silinmesi durdu{(names.Length == 0 ? "" : $": {names}")}. Bu kopyalar depolamada yer kaplamaya devam eder.";
        var computerOwned = stopped.Copies - stopped.Retryable;
        var retry = stopped.Retryable == 0 ? "" : " İlgili çalışma alanını açıp silmeyi yeniden başlatın.";
        var computer = computerOwned == 0 ? ""
            : $" Bunların {computerOwned} tanesini yedekleme bilgisayarı siler ve buradan yeniden başlatılamaz. O bilgisayarın açık olduğunu ve depolamaya erişebildiğini kontrol edin.";
        const string page = " Çalışma alanlarını web konsolunda Çalışma alanları sayfasında görebilirsiniz.";
        return ("Kopya silme işlemleri durdu", Where($"{happened}{retry}{computer}{page}", StoppedDeletionsPath, publicBaseUrl));
    }

    private static NotificationSeverity? CertificateSeverity(SystemStatusCertificate entry) => entry.State switch
    {
        CertificateStates.Expired or CertificateStates.Unusable => NotificationSeverity.Critical,
        CertificateStates.Expiring or CertificateStates.Unreachable => NotificationSeverity.Warning,
        CertificateStates.Unknown when entry.Source is CertificateSources.AgentMtls or PublicHttpsCertificateObserver.Source => NotificationSeverity.Warning,
        _ => null
    };

    private static (string Title, string Body) CertificateText(SystemStatusCertificate entry, string? publicBaseUrl)
    {
        var expiry = entry.ExpiresAt?.ToString("yyyy-MM-dd") is { } date ? date : "bilinmeyen bir tarih";
        var host = NotificationMessageFormatter.Flatten(entry.Subject);
        var (title, happened, todo) = entry.Source switch
        {
            CertificateSources.AgentMtls => entry.State switch
            {
                CertificateStates.Unknown => ("Yedekleme bilgisayarı sertifikasının bitiş tarihi okunamıyor", "En az bir yedekleme bilgisayarı sertifikasının bitiş tarihi okunamıyor.", "Yedekleme bilgisayarlarını kontrol edin ve gerekiyorsa müşteriden bilgisayarı kendi çalışma alanında yeniden kaydetmesini isteyin."),
                _ => (entry.State == CertificateStates.Expired ? "Yedekleme bilgisayarı sertifikasının süresi doldu" : "Yedekleme bilgisayarı sertifikasının süresi dolmak üzere",
                    $"{entry.Count} yedekleme bilgisayarı sertifikasının süresi dolmuş veya {entry.WarningDays} gün içinde dolacak.",
                    "Bu bilgisayarların açık ve bağlı olduğunu kontrol edin. Sertifikası yenilenmeyen bilgisayar için müşteriden kendi çalışma alanında yeniden kayıt yapmasını isteyin.")
            },
            CertificateSources.Issuer => entry.State == CertificateStates.Expired
                ? ("İmzalayan sertifikanın süresi doldu", $"Yedekleme bilgisayarı sertifikalarını imzalayan sertifikanın süresi {expiry} tarihinde doldu.", "Bu iş web konsolundan yapılamaz. Sunucuyu yöneten kişi imzalayan sertifika dosyasını yenilemeli ve sunucuyu yeniden başlatmalı.")
                : ("İmzalayan sertifikanın süresi dolmak üzere", $"Yedekleme bilgisayarı sertifikalarını imzalayan sertifikanın süresi {expiry} tarihinde dolacak ({entry.DaysRemaining} gün kaldı).", "Bu iş web konsolundan yapılamaz. Sunucuyu yöneten kişi süre dolmadan imzalayan sertifika dosyasını yenilemeli ve sunucuyu yeniden başlatmalı."),
            CertificateSources.Credential => entry.State == CertificateStates.Expired
                ? ("Yedekleme bilgisayarı kimlik bilgisinin süresi doldu", $"{entry.Count} yedekleme bilgisayarının kimlik bilgisinin süresi dolmuş, eksik veya iptal edilmiş. Bu bilgisayarlar yedekleme yapamaz.", "Müşteriden bu bilgisayarları kendi çalışma alanında yeniden kaydetmesini isteyin.")
                : ("Yedekleme bilgisayarı kimlik bilgisi eksik veya iptal edilmiş", $"{entry.Count} yedekleme bilgisayarının kimlik bilgisi eksik veya iptal edilmiş. Bu bilgisayarlar yedekleme yapamaz.", "Müşteriden bu bilgisayarları kendi çalışma alanında yeniden kaydetmesini isteyin."),
            _ => entry.State switch
            {
                CertificateStates.Expired => ("HTTPS sertifikasının süresi doldu", $"Sunucunun HTTPS sertifikasının süresi {expiry} tarihinde doldu.", "Sunucunun HTTPS sertifikasını hemen yenileyin."),
                CertificateStates.Expiring => ("HTTPS sertifikasının süresi dolmak üzere", $"Sunucunun HTTPS sertifikasının süresi {expiry} tarihinde dolacak ({entry.DaysRemaining} gün kaldı).", "Süre dolmadan sertifikayı yenileyin."),
                CertificateStates.Unreachable => ("HTTPS sertifikası alınamıyor", $"{host} adresinden kullanılabilir bir HTTPS sertifikası alınamadı.", "Sunucunun açık olduğunu ve HTTPS ayarlarını kontrol edin."),
                _ => ("HTTPS sertifikasının bitiş tarihi okunamıyor", $"{host} adresinden alınan sertifikanın bitiş tarihi okunamadı.", "Sunucunun HTTPS sertifikasını kontrol edin.")
            }
        };
        var onComputers = entry.Source is CertificateSources.AgentMtls or CertificateSources.Credential;
        var (path, page) = onComputers
            ? (ComputersPath, "Bilgisayarları ve çalışma alanlarını web konsolunda Yedekleme bilgisayarları sayfasında görebilirsiniz.")
            : (CertificatesPath, "Durumu web konsolunda Platform özeti sayfasındaki Sertifikalar bölümünde görebilirsiniz.");
        return (title, Where($"{happened} {todo} {page}", path, publicBaseUrl));
    }

    private static string Where(string text, string path, string? publicBaseUrl) =>
        publicBaseUrl is null ? text : $"{text} Sayfayı açmak için: {publicBaseUrl.TrimEnd('/')}{path}";

    private static string Shorten(string value) =>
        value.Length <= PlatformAlertCondition.MaximumSubjectLength
            ? value
            : value[..(PlatformAlertCondition.MaximumSubjectLength - 1)] + "…";
}
