using System.Text;
using BackupPlatform.Application.Monitoring;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Monitoring;
using BackupPlatform.Notifications;

namespace BackupPlatform.Api.Monitoring;

public sealed record FailedRunDigestContent(string Title, string Body, int Workspaces, int Runs, int ListedRuns);

public static class FailedRunDigest
{
    public const string ConditionKey = "runs:digest";
    public const string AuditPath = "/platform/audit";

    public static FailedRunDigestContent? Build(IReadOnlyList<FailedRunDigestRow> rows, int maxRuns, string? publicBaseUrl)
    {
        if (rows.Count == 0) return null;
        var workspaces = Workspaces(rows);
        var runs = workspaces.Sum(workspace => workspace.Count);
        var baseUrl = publicBaseUrl?.TrimEnd('/');
        var happened = $"{workspaces.Count} çalışma alanında {runs} yedekleme başarısız oldu.";
        var todo = " Belirtilen nedenleri giderin ve yedeklemelerin yeniden çalıştığını kontrol edin. Tüm kayıtlar web konsolunda Denetim kaydı sayfasındadır.";
        var body = new StringBuilder(happened).Append(todo);
        var listed = 0;
        foreach (var workspace in workspaces)
        {
            if (listed >= maxRuns) break;
            var covered = Math.Min(workspace.Count, maxRuns - listed);
            var head = Head(workspace);
            var summary = baseUrl is null ? head : $"{head} Çalışma alanı: {baseUrl}/platform/tenants/{workspace.TenantId:D}";
            var segment = baseUrl is not null && covered == workspace.Count ? $"{summary} {DetailLinks(workspace, baseUrl)}" : summary;
            var reserve = runs > listed + covered ? OverflowLine(runs - listed - covered, baseUrl).Length + 1 : 0;
            var available = PlatformAlertDelivery.MaximumBodyLength - body.Length - reserve - 1;
            if (segment.Length > available) segment = summary;
            if (segment.Length > available) segment = head;
            if (segment.Length > available) break;
            body.Append(' ').Append(segment);
            listed += covered;
        }
        if (runs > listed) body.Append(' ').Append(OverflowLine(runs - listed, baseUrl));
        return new FailedRunDigestContent($"Başarısız yedeklemeler: {runs}", body.ToString(), workspaces.Count, runs, listed);
    }

    private static List<Workspace> Workspaces(IReadOnlyList<FailedRunDigestRow> rows) =>
        rows.GroupBy(row => row.TenantId)
            .Select(group =>
            {
                var newest = group.OrderByDescending(row => row.LatestCompletedAt).ThenByDescending(row => row.RepresentativeRunId).First();
                return new Workspace(
                    group.Key, newest.TenantName, group.Sum(row => row.Count),
                    newest.RepresentativeJobId, newest.RepresentativeRunId,
                    group.Select(row => (row.TerminalReason, row.Count)).ToList());
            })
            .OrderByDescending(workspace => workspace.Count)
            .ThenBy(workspace => workspace.Name, StringComparer.Ordinal)
            .ToList();

    private static string DetailLinks(Workspace workspace, string baseUrl) =>
        $"İş: {baseUrl}/tenants/{workspace.TenantId:D}/backup-jobs/{workspace.JobId:D} " +
        $"Son başarısız yedekleme: {baseUrl}/tenants/{workspace.TenantId:D}/backup-runs/{workspace.RunId:D}";

    private static string Head(Workspace workspace)
    {
        var name = NotificationMessageFormatter.Flatten(workspace.Name);
        var causes = Summary(workspace.Causes);
        return $"{name} çalışma alanında {workspace.Count} yedekleme başarısız oldu: {causes}.";
    }

    private static string Summary(IReadOnlyList<(string? TerminalReason, int Count)> causes)
    {
        const string other = "diğer nedenler";
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (reason, count) in causes)
        {
            var text = CauseText(reason) ?? other;
            counts[text] = counts.GetValueOrDefault(text) + count;
        }
        var named = counts.Where(pair => pair.Key != other)
            .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(2).ToList();
        var rest = counts.Values.Sum() - named.Sum(pair => pair.Value);
        if (rest > 0) named.Add(new(other, rest));
        return string.Join(", ", named.Select(pair => $"{pair.Key} ({pair.Value})"));
    }

    private static string? CauseText(string? code) => code switch
    {
        BackupFailureCodes.PreCheckFailed => "yedekleme öncesi denetim başarısız oldu",
        BackupFailureCodes.SqlBackupFailed => "yedekleme tamamlanamadı",
        BackupFailureCodes.VerificationFailed => "yedek doğrulamadan geçemedi",
        BackupFailureCodes.HashFailed => "yedeğin sağlama toplamı hesaplanamadı",
        BackupFailureCodes.StorageWriteFailed => "yedek depolamaya yazılamadı",
        BackupFailureCodes.ReplicaVerificationFailed => "saklanan kopya doğrulamadan geçemedi",
        BackupFailureCodes.InternalError => "beklenmeyen bir hata oluştu",
        BackupFailureCodes.DatabaseUnavailable => "veritabanı sunucusuna ulaşılamadı",
        BackupFailureCodes.OperationTimedOut => "işlem zaman aşımına uğradı",
        BackupFailureCodes.StorageUnavailable => "depolama geçici olarak kullanılamadı",
        BackupFailureCodes.DatabaseNotFound => "veritabanı sunucuda bulunamadı",
        BackupFailureCodes.InvalidConfiguration => "yedekleme ayarları geçersiz",
        BackupFailureCodes.UnsupportedCapability => "veritabanı istenen yedekleme özelliğini desteklemiyor",
        BackupFailureCodes.AuthenticationFailed => "veritabanı kimlik bilgileri reddedildi",
        BackupFailureCodes.PermissionDenied => "gerekli bir yetki eksik",
        BackupFailureCodes.FolderIsLink => "depolama klasörü bir bağlantı, gerçek klasörü girin",
        BackupFailureCodes.QuotaExceeded => "depolama kotası aşıldı",
        BackupFailureCodes.StorageInsufficientSpace => "depolamada yeterli boş alan yok",
        BackupFailureCodes.StorageScopeNotConfigured => "merkezi depolama kapsamı tanımlı değil, platform yöneticisinin ayarlaması gerekiyor",
        BackupFailureCodes.StorageAuthenticationFailed => "depolama kayıtlı kimlik bilgilerini reddetti",
        BackupFailureCodes.StorageHostKeyMismatch => "depolama sunucusunun kimliği kayıtlı olanla eşleşmiyor",
        BackupFailureCodes.StorageUnsupportedSecurity => "paylaşım desteklenmeyen bir oturum açma veya şifreleme yöntemi istiyor",
        BackupFailureCodes.StorageShareNotFound => "paylaşım sunucuda bulunamadı",
        BackupFailureCodes.StorageFolderNotFound => "FTP klasörü sunucuda bulunamadı",
        BackupFailureCodes.StorageTlsNotOffered => "FTP sunucusu TLS sunmuyor",
        BackupFailureCodes.StorageCertificateUntrusted => "FTP sunucusunun sertifikası güvenilir değil",
        BackupFailureCodes.StorageCertificateMismatch => "FTP sunucusunun sertifikası kayıtlı parmak iziyle eşleşmiyor",
        BackupFailureCodes.StorageTlsSessionReuseRequired => "FTPS sunucusu veri bağlantısında TLS oturumu yeniden kullanımı istiyor. Sunucu adresini IP adresi yerine ana bilgisayar adıyla girin",
        BackupFailureCodes.EncryptionRequired => "iş şifreleme istiyor ama yedek şifrelenmedi",
        BackupFailureCodes.ServerCertificateUntrusted => "veritabanı sunucusunun sertifikası doğrulanamadı",
        BackupFailureCodes.ServerTlsUnavailable => "veritabanı sunucusu şifreli bağlantı sunmuyor",
        BackupFailureCodes.NetworkDenied => "depolama hedefi ağ güvenlik kurallarınca engellendi",
        BackupFailureCodes.AgentNotConfigured => "yedekleme bilgisayarındaki kurulum eksik",
        BackupFailureCodes.StagingInvalid => "geçici çalışma klasörü kullanılamıyor",
        BackupFailureCodes.SnapshotFailed => "kaynağın anlık görüntüsü alınamadı",
        BackupFailureCodes.ResultRefused => "sunucu sonucu kabul etmedi, yedekleme programı güncellenmeli",
        BackupFailureCodes.ResultNotAccepted => "sunucu yedekleme sonucunu kabul etmedi",
        BackupFailureCodes.ServerOutdated => "sunucu sürümü eski, sunucu güncellenmeli",
        BackupFailureCodes.Cancelled => "yedekleme iptal edildi",
        BackupFailureCodes.AgentLost => "yedekleme bilgisayarıyla bağlantı kesildi",
        BackupFailureCodes.ScheduleGraceExpired => "zamanlanan yedekleme süresi içinde başlayamadı",
        BackupFailureCodes.ChainAnchorMissing => "temel alınan tam yedek artık yok, yeni bir tam yedek alınmalı",
        BackupFailureCodes.ChainBroken => "yedek zinciri bozuldu, yeni bir tam yedek alınmalı",
        BackupFailureCodes.FileAccessDenied => "yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı",
        BackupFailureCodes.FileLocked => "yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı",
        BackupFailureCodes.FileBackupFailed => "dosya yedekleme işlemi tamamlanamadı",
        BackupFailureCodes.StagingDiskFull => "yedekleme bilgisayarının geçici klasöründe yer kalmadı",
        _ => null
    };

    private static string OverflowLine(int remaining, string? baseUrl)
    {
        var text = $"Listede olmayan {remaining} başarısız yedekleme daha var.";
        return baseUrl is null ? text : $"{text} Denetim kaydı: {baseUrl}{AuditPath}";
    }

    private sealed record Workspace(
        Guid TenantId, string Name, int Count, Guid JobId, Guid RunId, IReadOnlyList<(string? TerminalReason, int Count)> Causes);
}
