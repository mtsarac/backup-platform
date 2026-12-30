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

    public static FailedRunDigestContent? Build(
        IReadOnlyList<FailedRunDigestRow> rows, int maxRuns, string? publicBaseUrl, NotificationLanguage language = NotificationLanguages.Default)
    {
        if (rows.Count == 0) return null;
        var tr = language == NotificationLanguage.Turkish;
        var workspaces = Workspaces(rows);
        var runs = workspaces.Sum(workspace => workspace.Count);
        var baseUrl = publicBaseUrl?.TrimEnd('/');
        var happened = tr
            ? $"{workspaces.Count} çalışma alanında {runs} yedekleme başarısız oldu."
            : $"{runs} {(runs == 1 ? "backup run" : "backup runs")} failed in {workspaces.Count} {(workspaces.Count == 1 ? "workspace" : "workspaces")}.";
        var todo = tr
            ? " Belirtilen nedenleri giderin ve yedeklemelerin yeniden çalıştığını kontrol edin. Tüm kayıtlar web konsolunda Denetim kaydı sayfasındadır."
            : " Fix the causes listed and check that backups run again. All records are in the web console under Audit log.";
        var body = new StringBuilder(happened).Append(todo);
        var listed = 0;
        foreach (var workspace in workspaces)
        {
            if (listed >= maxRuns) break;
            var covered = Math.Min(workspace.Count, maxRuns - listed);
            var head = Head(workspace, language);
            var summary = baseUrl is null ? head : $"{head} {(tr ? "Çalışma alanı" : "Workspace")}: {baseUrl}/platform/tenants/{workspace.TenantId:D}";
            var segment = baseUrl is not null && covered == workspace.Count ? $"{summary} {DetailLinks(workspace, baseUrl, tr)}" : summary;
            var reserve = runs > listed + covered ? OverflowLine(runs - listed - covered, baseUrl, tr).Length + 1 : 0;
            var available = PlatformAlertDelivery.MaximumBodyLength - body.Length - reserve - 1;
            if (segment.Length > available) segment = summary;
            if (segment.Length > available) segment = head;
            if (segment.Length > available) break;
            body.Append(' ').Append(segment);
            listed += covered;
        }
        if (runs > listed) body.Append(' ').Append(OverflowLine(runs - listed, baseUrl, tr));
        return new FailedRunDigestContent(
            tr ? $"Başarısız yedeklemeler: {runs}" : $"Failed backups: {runs}",
            body.ToString(),
            workspaces.Count, runs, listed);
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

    private static string DetailLinks(Workspace workspace, string baseUrl, bool tr) =>
        $"{(tr ? "İş" : "Job")}: {baseUrl}/tenants/{workspace.TenantId:D}/backup-jobs/{workspace.JobId:D} " +
        $"{(tr ? "Son başarısız yedekleme" : "Latest failed run")}: {baseUrl}/tenants/{workspace.TenantId:D}/backup-runs/{workspace.RunId:D}";

    private static string Head(Workspace workspace, NotificationLanguage language)
    {
        var name = NotificationMessageFormatter.Flatten(workspace.Name);
        var causes = Summary(workspace.Causes, language == NotificationLanguage.Turkish);
        return language == NotificationLanguage.Turkish
            ? $"{name} çalışma alanında {workspace.Count} yedekleme başarısız oldu: {causes}."
            : $"{name}: {workspace.Count} failed: {causes}.";
    }

    private static string Summary(IReadOnlyList<(string? TerminalReason, int Count)> causes, bool tr)
    {
        var other = tr ? "diğer nedenler" : "other reasons";
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (reason, count) in causes)
        {
            var text = CauseText(reason, tr) ?? other;
            counts[text] = counts.GetValueOrDefault(text) + count;
        }
        var named = counts.Where(pair => pair.Key != other)
            .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(2).ToList();
        var rest = counts.Values.Sum() - named.Sum(pair => pair.Value);
        if (rest > 0) named.Add(new(other, rest));
        return string.Join(", ", named.Select(pair => $"{pair.Key} ({pair.Value})"));
    }

    private static string? CauseText(string? code, bool tr) => code switch
    {
        BackupFailureCodes.PreCheckFailed => tr ? "yedekleme öncesi denetim başarısız oldu" : "the check before the backup failed",
        BackupFailureCodes.SqlBackupFailed => tr ? "yedekleme tamamlanamadı" : "the backup could not be completed",
        BackupFailureCodes.VerificationFailed => tr ? "yedek doğrulamadan geçemedi" : "the backup did not pass verification",
        BackupFailureCodes.HashFailed => tr ? "yedeğin sağlama toplamı hesaplanamadı" : "the backup checksum could not be computed",
        BackupFailureCodes.StorageWriteFailed => tr ? "yedek depolamaya yazılamadı" : "the backup could not be written to storage",
        BackupFailureCodes.ReplicaVerificationFailed => tr ? "saklanan kopya doğrulamadan geçemedi" : "the stored copy did not pass verification",
        BackupFailureCodes.InternalError => tr ? "beklenmeyen bir hata oluştu" : "an unexpected error occurred",
        BackupFailureCodes.DatabaseUnavailable => tr ? "veritabanı sunucusuna ulaşılamadı" : "the database server could not be reached",
        BackupFailureCodes.OperationTimedOut => tr ? "işlem zaman aşımına uğradı" : "the operation timed out",
        BackupFailureCodes.StorageUnavailable => tr ? "depolama geçici olarak kullanılamadı" : "the backup storage was temporarily unavailable",
        BackupFailureCodes.DatabaseNotFound => tr ? "veritabanı sunucuda bulunamadı" : "the database does not exist on the server",
        BackupFailureCodes.InvalidConfiguration => tr ? "yedekleme ayarları geçersiz" : "the backup settings are invalid",
        BackupFailureCodes.UnsupportedCapability => tr ? "veritabanı istenen yedekleme özelliğini desteklemiyor" : "the database does not support the requested backup feature",
        BackupFailureCodes.AuthenticationFailed => tr ? "veritabanı kimlik bilgileri reddedildi" : "the database credentials were rejected",
        BackupFailureCodes.PermissionDenied => tr ? "gerekli bir yetki eksik" : "a required permission is missing",
        BackupFailureCodes.FolderIsLink => tr ? "depolama klasörü bir bağlantı, gerçek klasörü girin" : "the storage folder is a link, enter the real folder",
        BackupFailureCodes.QuotaExceeded => tr ? "depolama kotası aşıldı" : "the storage quota was exceeded",
        BackupFailureCodes.StorageInsufficientSpace => tr ? "depolamada yeterli boş alan yok" : "the backup storage has too little free space",
        BackupFailureCodes.StorageScopeNotConfigured => tr ? "merkezi depolama kapsamı tanımlı değil, platform yöneticisinin ayarlaması gerekiyor" : "the central storage scope is not configured and the platform administrator must fix it",
        BackupFailureCodes.StorageAuthenticationFailed => tr ? "depolama kayıtlı kimlik bilgilerini reddetti" : "the backup storage rejected the stored credentials",
        BackupFailureCodes.StorageHostKeyMismatch => tr ? "depolama sunucusunun kimliği kayıtlı olanla eşleşmiyor" : "the storage server identity does not match the saved one",
        BackupFailureCodes.StorageUnsupportedSecurity => tr ? "paylaşım desteklenmeyen bir oturum açma veya şifreleme yöntemi istiyor" : "the share needs a sign-in or encryption method the platform does not support",
        BackupFailureCodes.StorageShareNotFound => tr ? "paylaşım sunucuda bulunamadı" : "the share was not found on the server",
        BackupFailureCodes.StorageFolderNotFound => tr ? "FTP klasörü sunucuda bulunamadı" : "the FTP folder was not found on the server",
        BackupFailureCodes.StorageTlsNotOffered => tr ? "FTP sunucusu TLS sunmuyor" : "the FTP server does not offer TLS",
        BackupFailureCodes.StorageCertificateUntrusted => tr ? "FTP sunucusunun sertifikası güvenilir değil" : "the FTP server certificate is not trusted",
        BackupFailureCodes.StorageCertificateMismatch => tr ? "FTP sunucusunun sertifikası kayıtlı parmak iziyle eşleşmiyor" : "the FTP server certificate does not match the saved fingerprint",
        BackupFailureCodes.StorageTlsSessionReuseRequired => tr ? "FTPS sunucusu veri bağlantısında TLS oturumu yeniden kullanımı istiyor" : "the FTPS server requires TLS session reuse on the data connection",
        BackupFailureCodes.EncryptionRequired => tr ? "iş şifreleme istiyor ama yedek şifrelenmedi" : "the job requires encryption but the backup was not encrypted",
        BackupFailureCodes.ServerCertificateUntrusted => tr ? "veritabanı sunucusunun sertifikası doğrulanamadı" : "the database server certificate could not be verified",
        BackupFailureCodes.ServerTlsUnavailable => tr ? "veritabanı sunucusu şifreli bağlantı sunmuyor" : "the database server does not offer an encrypted connection",
        BackupFailureCodes.NetworkDenied => tr ? "depolama hedefi ağ güvenlik kurallarınca engellendi" : "the storage destination is blocked by the network security rules",
        BackupFailureCodes.AgentNotConfigured => tr ? "yedekleme bilgisayarındaki kurulum eksik" : "the backup computer is not set up completely",
        BackupFailureCodes.StagingInvalid => tr ? "geçici çalışma klasörü kullanılamıyor" : "the temporary working folder cannot be used",
        BackupFailureCodes.SnapshotFailed => tr ? "kaynağın anlık görüntüsü alınamadı" : "the snapshot of the source could not be created",
        BackupFailureCodes.ResultRefused => tr ? "sunucu sonucu kabul etmedi, yedekleme programı güncellenmeli" : "the server refused the result, update the backup program",
        BackupFailureCodes.ResultNotAccepted => tr ? "sunucu yedekleme sonucunu kabul etmedi" : "the server did not accept the backup result",
        BackupFailureCodes.ServerOutdated => tr ? "sunucu sürümü eski, sunucu güncellenmeli" : "the server is out of date, update the server",
        BackupFailureCodes.Cancelled => tr ? "yedekleme iptal edildi" : "the backup was cancelled",
        BackupFailureCodes.AgentLost => tr ? "yedekleme bilgisayarıyla bağlantı kesildi" : "the backup computer lost contact",
        BackupFailureCodes.ScheduleGraceExpired => tr ? "zamanlanan yedekleme süresi içinde başlayamadı" : "the scheduled backup could not start in time",
        BackupFailureCodes.ChainAnchorMissing => tr ? "temel alınan tam yedek artık yok, yeni bir tam yedek alınmalı" : "the full backup it builds on is gone, take a new full backup",
        BackupFailureCodes.ChainBroken => tr ? "yedek zinciri bozuldu, yeni bir tam yedek alınmalı" : "the backup chain is broken, take a new full backup",
        BackupFailureCodes.FileAccessDenied => tr ? "yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı" : "a file or folder to back up could not be read because of missing permissions",
        BackupFailureCodes.FileLocked => tr ? "yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı" : "a file to back up could not be read because another program is using it",
        BackupFailureCodes.FileBackupFailed => tr ? "dosya yedekleme işlemi tamamlanamadı" : "the file backup could not be completed",
        BackupFailureCodes.StagingDiskFull => tr ? "yedekleme bilgisayarının geçici klasöründe yer kalmadı" : "there is no space left in the backup computer's temporary folder",
        _ => null
    };

    private static string OverflowLine(int remaining, string? baseUrl, bool tr)
    {
        var text = tr ? $"Listede olmayan {remaining} başarısız yedekleme daha var." : $"There are {remaining} more failed runs not listed here.";
        return baseUrl is null ? text : $"{text} {(tr ? "Denetim kaydı" : "Audit log")}: {baseUrl}{AuditPath}";
    }

    private sealed record Workspace(
        Guid TenantId, string Name, int Count, Guid JobId, Guid RunId, IReadOnlyList<(string? TerminalReason, int Count)> Causes);
}
