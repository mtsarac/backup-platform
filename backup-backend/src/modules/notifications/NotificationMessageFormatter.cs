using BackupPlatform.Domain.Backups;
using System.Globalization;
using BackupPlatform.Domain.Notifications;

namespace BackupPlatform.Notifications;

public sealed record RenderedMessage(string Subject, string Text, string Short);

public static class NotificationLanguages
{
    public const NotificationLanguage Default = NotificationLanguage.Turkish;

    public static NotificationLanguage Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return Default;
        NotificationLanguage? best = null;
        var bestQuality = -1d;
        foreach (var entry in header.Split(','))
        {
            var parts = entry.Split(';', 2, StringSplitOptions.TrimEntries);
            var tag = parts[0];
            var quality = 1d;
            if (parts.Length == 2 && parts[1].StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                && !double.TryParse(parts[1][2..], NumberStyles.Float, CultureInfo.InvariantCulture, out quality)) quality = 0d;
            NotificationLanguage? language =
                tag.Equals("tr", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("tr-", StringComparison.OrdinalIgnoreCase) ? NotificationLanguage.Turkish
                : tag.Equals("en", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase) ? NotificationLanguage.English
                : null;
            if (language is null || quality <= 0 || quality <= bestQuality) continue;
            best = language;
            bestQuality = quality;
        }
        return best ?? Default;
    }
}

public static class NotificationMessageFormatter
{
    public const string Product = "Backup Platform";
    private const int ShortLimit = 160;

    public static RenderedMessage Render(NotificationEventSnapshot e, NotificationLanguage language = NotificationLanguages.Default)
    {
        var tr = language == NotificationLanguage.Turkish;
        if (e.Type == NotificationEventTypes.RecipientVerification)
        {
            var subject = tr ? $"[{Product}] E-posta adresinizi doğrulayın" : $"[{Product}] Confirm your email address";
            return new RenderedMessage(subject, tr
                ? $"Bir {Product} hesabının yöneticisi, yedekleme uyarı e-postalarının bu adrese gönderilmesini istedi. Doğrulamadan önce hiçbir şey gönderilmez.\n\nBunu beklemiyorsanız bu e-postayı yok sayın."
                : $"An administrator of a {Product} account asked to send backup alert emails to this address. Nothing is sent until you confirm.\n\nIf you did not expect this, ignore this email.", subject);
        }
        var name = Flatten(e.SubjectName);
        var (title, detail) = e.Phase switch
        {
            NotificationPhase.Test => tr
                ? ("Test bildirimi", $"Bu, \"{name}\" kanalı için bir test bildirimidir. Bunu okuyabiliyorsanız gönderim çalışıyor demektir.")
                : ("Test notification", $"This is a test notification for the channel \"{name}\". If you can read it, delivery works."),
            NotificationPhase.Recovered => Recovered(e.Type, name, tr),
            _ => Raised(e, name, tr)
        };
        var severityWord = SeverityText(e.Severity, tr);
        var label = e.Phase == NotificationPhase.Raised ? severityWord
            : e.Phase == NotificationPhase.Recovered ? (tr ? "Çözüldü" : "Recovered") : "Test";
        var text = tr
            ? $"{detail}\n\nÖnem derecesi: {severityWord}\nZaman (UTC): {e.OccurredAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}\n\nBu ileti {Product} tarafından otomatik olarak gönderilmiştir. Bildirimleri web konsolunda Bildirimler bölümünden yönetebilirsiniz."
            : $"{detail}\n\nSeverity: {severityWord}\nTime (UTC): {e.OccurredAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}\n\nThis is an automated message from {Product}. Manage notifications under Notifications in the web console.";
        var shortText = $"[{Product}] {label.ToUpper(Culture(tr))}: {title}";
        return new RenderedMessage($"[{Product}] {title}", text, shortText.Length <= ShortLimit ? shortText : Truncate(shortText, ShortLimit - 1) + "…");
    }

    public static string ConfirmLine(NotificationLanguage language) => language == NotificationLanguage.Turkish ? "Bu adresi doğrulamak için şu bağlantıyı açın:" : "To confirm this address, open:";

    public static string UnsubscribeLine(NotificationLanguage language) => language == NotificationLanguage.Turkish ? "Bu e-postaları almayı bırakmak için şu bağlantıyı açın:" : "To stop receiving these emails, open:";

    public static string Size(long bytes, NotificationLanguage language = NotificationLanguages.Default)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (unit < units.Length - 1 && Math.Round(value, 1) >= 1000)
        {
            value /= 1000;
            unit++;
        }
        return $"{value.ToString("0.#", Culture(language == NotificationLanguage.Turkish))} {units[unit]}";
    }

    private static CultureInfo Culture(bool tr) => tr ? CultureInfo.GetCultureInfo("tr-TR") : CultureInfo.InvariantCulture;

    private static string SeverityText(NotificationSeverity severity, bool tr) => severity switch
    {
        NotificationSeverity.Critical => tr ? "Kritik" : "Critical",
        NotificationSeverity.Warning => tr ? "Uyarı" : "Warning",
        _ => tr ? "Bilgi" : "Info"
    };

    private static (string Title, string Detail) Raised(NotificationEventSnapshot e, string name, bool tr)
    {
        string Fact(string key) => e.Facts.TryGetValue(key, out var value) ? Flatten(value) : (tr ? "bilinmiyor" : "unknown");
        string Fixed(string key, string fallback) => e.Facts.TryGetValue(key, out var value) ? Flatten(value) : fallback;
        var quota = Fixed("state", "critical") switch
        {
            "exceeded" => tr ? "aşıldı" : "exceeded",
            "warning" => tr ? "uyarı" : "warning",
            _ => tr ? "kritik" : "critical"
        };
        var replicas = Fixed("status", "degraded") == "insufficient" ? (tr ? "yetersiz" : "insufficient") : (tr ? "azaldı" : "degraded");
        string Bytes(string key) => e.Facts.TryGetValue(key, out var value) && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes)
            ? Size(bytes, tr ? NotificationLanguage.Turkish : NotificationLanguage.English) : (tr ? "bilinmiyor" : "unknown");
        var reason = ReasonText(e.Facts.TryGetValue("code", out var code) ? code : null, tr);
        return e.Type switch
        {
            NotificationEventTypes.BackupFailed => tr
                ? ($"Yedekleme başarısız: {name}", $"\"{name}\" işinin bir yedekleme denemesi başarısız oldu ({reason}).")
                : ($"Backup failed: {name}", $"A backup run of job \"{name}\" failed ({reason})."),
            NotificationEventTypes.BackupStale => tr
                ? ($"Yakın zamanda başarılı yedekleme yok: {name}", $"\"{name}\" işi yaklaşık {Fact("hours")} saattir başarılı bir yedekleme tamamlamadı.")
                : ($"No recent successful backup: {name}", $"Job \"{name}\" has not completed a successful backup for about {Fact("hours")} hours."),
            NotificationEventTypes.AgentOffline => tr
                ? ($"Yedekleme bilgisayarı çevrimdışı: {name}", $"\"{name}\" yedekleme bilgisayarı yaklaşık {Fact("minutes")} dakikadır görülmedi.")
                : ($"Backup computer offline: {name}", $"Backup computer \"{name}\" has not been seen for about {Fact("minutes")} minutes."),
            NotificationEventTypes.QuotaCritical => tr
                ? ($"Depolama kotası {quota}: %{Fact("percent")} kullanıldı", $"Yedekleme depolama alanı sınırın %{Fact("percent")} düzeyinde ({quota}).")
                : ($"Storage quota {quota}: {Fact("percent")}% used", $"The backup storage is at {Fact("percent")}% of its limit ({quota})."),
            NotificationEventTypes.ReplicaDegraded => tr
                ? ($"Yedek kopyaları {replicas}: {name}", $"\"{name}\" işinin son yedeği için gereken {Fact("required")} doğrulanmış kopyadan yalnızca {Fact("verified")} tanesi var.")
                : ($"Backup replicas {replicas}: {name}", $"The latest backup of job \"{name}\" has {Fact("verified")} of {Fact("required")} required verified replicas."),
            NotificationEventTypes.StorageCapacityCritical => tr
                ? ($"Depolama kapasitesi kritik: {name}", $"\"{name}\" depolama hedefi %{Fact("percent")} doluluğa ulaştı (%90 kritik eşik aşıldı).")
                : ($"Storage capacity critical: {name}", $"Storage target \"{name}\" is at {Fact("percent")}% capacity (critical threshold 90% exceeded)."),
            NotificationEventTypes.BackupSizeSmall => tr
                ? ($"Yedek beklenenden çok küçük: {name}", $"\"{name}\" işinin yeni tam yedeği {Bytes("sizeBytes")} boyutunda; bir önceki tam yedek {Bytes("previousSizeBytes")} boyutundaydı.")
                : ($"Backup much smaller than expected: {name}", $"The latest full backup of job \"{name}\" is {Bytes("sizeBytes")}; the previous full backup was {Bytes("previousSizeBytes")}."),
            NotificationEventTypes.BackupShareCreated => tr
                ? ($"Paylaşım oluşturuldu: {name}", $"\"{name}\" için bir yedek paylaşımı oluşturuldu.")
                : ($"Backup share created: {name}", $"A backup share was created for \"{name}\"."),
            NotificationEventTypes.BackupShareExtended => tr
                ? ($"Paylaşım süresi uzatıldı: {name}", $"\"{name}\" için bir yedek paylaşımının süresi uzatıldı.")
                : ($"Backup share extended: {name}", $"A backup share for \"{name}\" was extended."),
            NotificationEventTypes.BackupShareRevoked => tr
                ? ($"Paylaşım iptal edildi: {name}", $"\"{name}\" için bir yedek paylaşımı iptal edildi.")
                : ($"Backup share revoked: {name}", $"A backup share for \"{name}\" was revoked."),
            _ => tr
                ? ($"Bildirim: {name}", $"\"{name}\" için bir olay gerçekleşti.")
                : ($"Notification: {name}", $"An event occurred for \"{name}\".")
        };
    }

    private static (string Title, string Detail) Recovered(string type, string name, bool tr) => type switch
    {
        NotificationEventTypes.BackupStale => tr
            ? ($"Yedeklemeler yeniden başarılı: {name}", $"\"{name}\" işi yeniden başarılı bir yedekleme tamamladı.")
            : ($"Backups succeeding again: {name}", $"Job \"{name}\" completed a successful backup again."),
        NotificationEventTypes.AgentOffline => tr
            ? ($"Yedekleme bilgisayarı yeniden çevrimiçi: {name}", $"\"{name}\" yedekleme bilgisayarı yeniden bağlandı.")
            : ($"Backup computer back online: {name}", $"Backup computer \"{name}\" is connected again."),
        NotificationEventTypes.QuotaCritical => tr
            ? ("Depolama kotası kullanımı eşiğin altına indi", "Yedekleme depolama alanı kullanımı bildirilen eşiğin yeniden altına indi.")
            : ("Storage quota usage back below a threshold", "The backup storage usage is below the reported threshold again."),
        NotificationEventTypes.ReplicaDegraded => tr
            ? ($"Yedek kopyaları yeniden sağlıklı: {name}", $"\"{name}\" işinin son yedeği kopya gereksinimini yeniden karşılıyor.")
            : ($"Backup replicas healthy again: {name}", $"The latest backup of job \"{name}\" meets its replica requirement again."),
        NotificationEventTypes.StorageCapacityCritical => tr
            ? ($"Depolama kapasitesi yeniden sağlıklı: {name}", $"\"{name}\" depolama hedefi yeniden kritik eşiğin altında.")
            : ($"Storage capacity healthy again: {name}", $"Storage target \"{name}\" is below the critical threshold again."),
        _ => tr
            ? ($"Çözüldü: {name}", $"\"{name}\" için oluşan durum sona erdi.")
            : ($"Resolved: {name}", $"The condition for \"{name}\" has ended.")
    };

    private static string ReasonText(string? code, bool tr) => code switch
    {
        "agent_lost" => tr ? "yedekleme bilgisayarıyla bağlantı kesildi" : "the backup computer lost contact",
        "timeout" => tr ? "zaman aşımına uğradı" : "it timed out",
        "authentication_failed" => tr ? "kimlik doğrulaması başarısız" : "authentication failed",
        "network_denied" => tr ? "sunucuya erişim ağ güvenlik politikası tarafından engellendi" : "access was blocked by the network security policy",
        "network_unavailable" => tr ? "depolama sunucusuna ağ üzerinden ulaşılamadı" : "the storage server could not be reached over the network",
        "secret_unavailable" => tr ? "kimlik bilgisi kullanılamıyor" : "the credential is unavailable",
        "insufficient_space" or "disk_full" => tr ? "depolamada yeterli boş alan yok" : "there is not enough free space in storage",
        "QuotaExceeded" => tr ? "depolama kotası aşıldı" : "the storage quota was exceeded",
        "invalid_configuration" => tr ? "bağlantı ayarı geçersiz" : "the connection setting is invalid",
        "StorageScopeNotConfigured" or "storage_scope_not_configured" => tr ? "merkezi depolama kapsamı tanımlı değil, platform yöneticisinin ayarlaması gerekiyor" : "the central storage scope is not configured and the platform administrator must fix it",
        "admission_denied" => tr ? "yeni yedekleme başlatılamadı" : "a new backup could not be started",
        BackupFailureCodes.ChainAnchorMissing => tr ? "temel alınan tam yedek artık yok, yeni bir tam yedek alınmalı" : "the full backup it builds on is gone, take a new full backup",
        BackupFailureCodes.ChainBroken => tr ? "yedek zinciri bozuldu, yeni bir tam yedek alınmalı" : "the backup chain is broken, take a new full backup",
        BackupFailureCodes.FileAccessDenied => tr ? "yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı" : "a file or folder to back up could not be read because of missing permissions",
        BackupFailureCodes.FolderIsLink => tr ? "depolama klasörü bir bağlantı, gerçek klasörü girin" : "the storage folder is a link, enter the real folder",
        BackupFailureCodes.FileLocked => tr ? "yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı" : "a file to back up could not be read because another program is using it",
        BackupFailureCodes.FileBackupFailed => tr ? "dosya yedekleme işlemi tamamlanamadı" : "the file backup could not be completed",
        BackupFailureCodes.StagingDiskFull => tr ? "yedekleme bilgisayarının geçici klasöründe yer kalmadı" : "there is no space left in the backup computer's temporary folder",
        BackupFailureCodes.StagingInvalid => tr ? "yedekleme programının geçici klasörüne yazılamadı" : "could not write to the backup program's temporary folder",
        BackupFailureCodes.StorageFolderNotFound => tr ? "FTP klasörü sunucuda bulunamadı" : "the FTP folder was not found on the server",
        BackupFailureCodes.StorageTlsNotOffered => tr ? "FTP sunucusu TLS sunmuyor" : "the FTP server does not offer TLS",
        BackupFailureCodes.StorageCertificateUntrusted => tr ? "FTP sunucusunun sertifikası güvenilir değil" : "the FTP server certificate is not trusted",
        BackupFailureCodes.StorageCertificateMismatch => tr ? "FTP sunucusunun sertifikası kayıtlı parmak iziyle eşleşmiyor" : "the FTP server certificate does not match the saved fingerprint",
        BackupFailureCodes.StorageTlsSessionReuseRequired => tr ? "FTPS sunucusu veri bağlantısında TLS oturumu yeniden kullanımı istiyor. Sunucu adresini IP adresi yerine ana bilgisayar adıyla girin" : "the FTPS server requires TLS session reuse on the data connection. Enter the server's host name instead of its IP address",
        _ => tr ? "ayrıntılar için web konsoluna bakın" : "see the web console for details"
    };

    public static string Flatten(string value)
    {
        var chars = value.Select(character => char.IsControl(character) ? ' ' : character).ToArray();
        var text = new string(chars).Trim();
        return Truncate(text, 100);
    }

    private static string Truncate(string text, int length)
    {
        if (text.Length <= length) return text;
        return char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];
    }
}
