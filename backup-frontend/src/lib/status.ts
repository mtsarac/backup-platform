import { tx } from '@/lib/i18n'

export type StatusLevel = 'safe' | 'attention' | 'urgent' | 'running' | 'pending' | 'info' | 'neutral'
export interface StatusMeta { level: StatusLevel; label: string }
export type StatusVariant = 'success' | 'warning' | 'error' | 'running' | 'pending' | 'neutral'
export const levelVariant: Record<StatusLevel, StatusVariant> = { safe: 'success', attention: 'warning', urgent: 'error', running: 'running', pending: 'pending', info: 'neutral', neutral: 'neutral' }

export function levelLabel(level: StatusLevel): string | undefined {
  switch (level) {
    case 'safe': return tx("Güvende")
    case 'attention': return tx("Dikkat")
    case 'urgent': return tx("Acil")
    case 'running': return tx("Çalışıyor")
    case 'pending': return tx("Beklemede")
    case 'info': return tx("Bilgi")
    default: return undefined
  }
}

const dictionary = {
  general: {
    Pending: { level: 'pending', get label() { return tx("Sırada bekliyor") } },
    Leased: { level: 'running', get label() { return tx("Agent görevi aldı") } },
    Running: { level: 'running', get label() { return tx("Çalışıyor") } },
    RetryPending: { level: 'attention', get label() { return tx("Yeniden denenecek") } },
    Paused: { level: 'attention', get label() { return tx('Duraklatıldı') } },
    CancellationRequested: { level: 'attention', get label() { return tx("İptal isteniyor") } },
    Succeeded: { level: 'safe', get label() { return tx("Başarılı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    Cancelled: { level: 'neutral', get label() { return tx("İptal edildi") } },
    AgentLost: { level: 'urgent', get label() { return tx("Agent bağlantısı kaybedildi") } },
    Active: { level: 'safe', get label() { return tx("Etkin") } },
    Disabled: { level: 'attention', get label() { return tx("Devre dışı") } },
    Revoked: { level: 'urgent', get label() { return tx("Erişimi iptal edildi") } },
    online: { level: 'safe', get label() { return tx("Çevrimiçi") } },
    offline: { level: 'neutral', get label() { return tx("Çevrimdışı") } },
    unknown: { level: 'neutral', get label() { return tx("Bağlantı bilinmiyor") } },
    Available: { level: 'safe', get label() { return tx("Kullanılabilir") } },
    Quarantined: { level: 'attention', get label() { return tx("Karantinada · sahiplik incelemesi gerekli") } },
    DeletePending: { level: 'attention', get label() { return tx("Silme bekliyor") } },
    DeleteFailed: { level: 'urgent', get label() { return tx("Silme başarısız") } },
    Deleted: { level: 'neutral', get label() { return tx("Silindi") } },
    Deleting: { level: 'attention', get label() { return tx("Fiziksel silme sürüyor") } },
    Unverified: { level: 'attention', get label() { return tx("Doğrulanmadı") } },
    Verified: { level: 'safe', get label() { return tx("Doğrulandı") } },
  },
  agent: {
    Active: { level: 'safe', get label() { return tx("Etkin") } },
    PendingEnrollment: { level: 'pending', get label() { return tx("Kayıt bekliyor") } },
    Disabled: { level: 'attention', get label() { return tx("Devre dışı") } },
    Revoked: { level: 'urgent', get label() { return tx("İptal edildi") } },
    VersionMismatch: { level: 'urgent', get label() { return tx("Protokol sürümü uyumsuz") } },
    Online: { level: 'safe', get label() { return tx("Çevrimiçi") } },
    Offline: { level: 'neutral', get label() { return tx("Çevrimdışı") } },
    Unknown: { level: 'neutral', get label() { return tx("Bilinmiyor") } },
    online: { level: 'safe', get label() { return tx("Çevrimiçi") } },
    offline: { level: 'neutral', get label() { return tx("Çevrimdışı") } },
    unknown: { level: 'neutral', get label() { return tx("Bilinmiyor") } },
  },
  capability: {
    Supported: { level: 'safe', get label() { return tx("Destekleniyor") } },
    Unsupported: { level: 'neutral', get label() { return tx("Desteklenmiyor") } },
    Unknown: { level: 'attention', get label() { return tx("Bilinmiyor") } },
  },
  replication: {
    Healthy: { level: 'safe', get label() { return tx("Kopyalar sağlam") } },
    Degraded: { level: 'attention', get label() { return tx("Kopya koruması eksik") } },
    InsufficientReplicas: { level: 'urgent', get label() { return tx("Yeterli sağlam kopya yok") } },
    Unavailable: { level: 'urgent', get label() { return tx("Sağlam kopya yok") } },
  },
  destination: {
    Repairing: { level: 'info', get label() { return tx("Onarılıyor") } },
    Damaged: { level: 'urgent', get label() { return tx("Hasarlı") } },
    Verified: { level: 'safe', get label() { return tx("Doğrulandı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    Cancelled: { level: 'neutral', get label() { return tx("İptal edildi") } },
    NotAttempted: { level: 'neutral', get label() { return tx("Denenmedi") } },
    Deleted: { level: 'neutral', get label() { return tx("Silindi") } },
  },
  reachability: {
    Reachable: { level: 'safe', get label() { return tx("Erişilebilir") } },
    Unreachable: { level: 'urgent', get label() { return tx("Erişilemiyor") } },
    Unknown: { level: 'neutral', get label() { return tx("Bilinmiyor") } },
  },
  access: {
    CredentialsRequired: { level: 'attention', get label() { return tx("Kimlik bilgisi gerekli") } },
    Authenticated: { level: 'safe', get label() { return tx("Kimlik doğrulandı") } },
    AuthenticationFailed: { level: 'urgent', get label() { return tx("Kimlik doğrulaması başarısız") } },
    Unreachable: { level: 'urgent', get label() { return tx("Bağlanılamadı") } },
    Error: { level: 'urgent', get label() { return tx("Hata") } },
    Unknown: { level: 'neutral', get label() { return tx("Bilinmiyor") } },
  },
  presence: {
    Present: { level: 'safe', get label() { return tx("Mevcut") } },
    Missing: { level: 'neutral', get label() { return tx("Kayıp") } },
  },
  lastChange: {
    Discovered: { level: 'info', get label() { return tx("Yeni") } },
    Changed: { level: 'attention', get label() { return tx("Değişti") } },
    Recovered: { level: 'safe', get label() { return tx("Yeniden erişilebilir") } },
    Unreachable: { level: 'urgent', get label() { return tx("Erişilemiyor") } },
    Missing: { level: 'neutral', get label() { return tx("Kayboldu") } },
    Reappeared: { level: 'info', get label() { return tx("Yeniden göründü") } },
  },
  fullBackup: {
    Supported: { level: 'safe', get label() { return tx("Full Backup destekleniyor") } },
    Unsupported: { level: 'urgent', get label() { return tx("Full Backup desteklenmiyor") } },
    Unknown: { level: 'neutral', get label() { return tx("Full Backup durumu bilinmiyor") } },
  },
  databaseState: {
    Online: { level: 'safe', get label() { return tx("Çevrimiçi") } },
    Offline: { level: 'attention', get label() { return tx("Çevrimdışı") } },
    Unknown: { level: 'neutral', get label() { return tx("Bilinmiyor") } },
  },
  sourceStatus: {
    Scanned: { level: 'safe', get label() { return tx("Tarandı") } },
    Unavailable: { level: 'attention', get label() { return tx("Kullanılamıyor") } },
    Disabled: { level: 'neutral', get label() { return tx("Kapalı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
  },
  scanOutcome: {
    Completed: { level: 'safe', get label() { return tx("Tamamlandı") } },
    Partial: { level: 'attention', get label() { return tx("Kısmen tamamlandı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
  },
  scanState: {
    Idle: { level: 'neutral', get label() { return tx("Boşta") } },
    Requested: { level: 'pending', get label() { return tx("Tarama istendi") } },
    Running: { level: 'running', get label() { return tx("Taranıyor") } },
  },
  wrapKey: {
    Active: { level: 'safe', get label() { return tx("Etkin") } },
    DecryptOnly: { level: 'info', get label() { return tx("Yalnızca çözme") } },
    Retired: { level: 'neutral', get label() { return tx("Emekli") } },
  },
  encryptionPolicy: {
    Off: { level: 'neutral', get label() { return tx("Kapalı") } },
    Optional: { level: 'safe', get label() { return tx("İsteğe bağlı") } },
    Required: { level: 'safe', get label() { return tx("Zorunlu") } },
  },
  subscription: {
    Active: { level: 'safe', get label() { return tx("Etkin") } },
    Suspended: { level: 'attention', get label() { return tx("Askıda") } },
    Expired: { level: 'urgent', get label() { return tx("Süresi doldu") } },
    Superseded: { level: 'neutral', get label() { return tx("Değiştirildi") } },
    NoSubscription: { level: 'neutral', get label() { return tx("Abonelik yok") } },
  },
  quota: {
    Normal: { level: 'safe', get label() { return tx("Normal") } },
    Warning: { level: 'attention', get label() { return tx("Warning") } },
    Critical: { level: 'urgent', get label() { return tx("Critical") } },
    OverQuota: { level: 'urgent', get label() { return tx("OverQuota") } },
    Unlimited: { level: 'info', get label() { return tx("Unlimited") } },
  },
  verification: {
    Restored: { level: 'safe', get label() { return tx("Başarılı · Restored") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız · Failed") } },
    NotRun: { level: 'neutral', get label() { return tx("Çalışmadı · NotRun") } },
  },
  backupType: {
    Full: { level: 'neutral', get label() { return tx("Tam yedek") } },
    Differential: { level: 'neutral', get label() { return tx("Fark yedeği") } },
    TransactionLog: { level: 'neutral', get label() { return tx("İşlem günlüğü yedeği") } },
  },
  chainState: {
    Active: { level: 'safe', get label() { return tx("Kesintisiz") } },
    Closed: { level: 'neutral', get label() { return tx("Kapandı") } },
    Broken: { level: 'urgent', get label() { return tx("Koptu") } },
  },
  restorePartOutcome: {
    Applied: { level: 'safe', get label() { return tx("Uygulandı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    Cancelled: { level: 'neutral', get label() { return tx("İptal edildi") } },
    Pending: { level: 'pending', get label() { return tx("Bekliyor") } },
    NotApplied: { level: 'neutral', get label() { return tx("Uygulanmadı") } },
  },
  verificationMethod: {
    ReadBack: { level: 'neutral', get label() { return tx("Geri okuma") } },
    ServerSideChecksum: { level: 'neutral', get label() { return tx("Sunucu tarafı sağlama toplamı") } },
    ObjectMissing: { level: 'neutral', get label() { return tx("Nesne bulunamadı") } },
    ContentDamaged: { level: 'urgent', get label() { return tx("Hasarlı") } },
  },
  occurrenceOutcome: {
    SkippedOverlap: { level: 'pending', get label() { return tx('Çakışma nedeniyle atlandı') } },
    MissedGraceExpired: { level: 'urgent', get label() { return tx('Zamanında başlayamadı') } },
    MissedSuperseded: { level: 'neutral', get label() { return tx('Sonraki zamanlama yerine geçti') } },
    JobDisabled: { level: 'neutral', get label() { return tx('İş devre dışı') } },
    AdmissionDenied: { level: 'urgent', get label() { return tx('Reddedildi') } },
    SkippedNoChain: { level: 'urgent', get label() { return tx('Zincir yok') } },
  },
  engine: {
    mssql: { level: 'neutral', label: 'SQL Server' },
    postgres: { level: 'neutral', label: 'PostgreSQL' },
    'file-system': { level: 'neutral', get label() { return tx("Dosya / Klasör") } },
  },
  connectionTest: {
    Succeeded: { level: 'safe', get label() { return tx("Başarılı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    NotTestable: { level: 'neutral', get label() { return tx("Test edilemez") } },
  },
  provider: {
    Available: { level: 'safe', get label() { return tx("Kullanılabilir") } },
    Planned: { level: 'neutral', get label() { return tx("Yakında") } },
  },
  ownership: {
    PlatformManaged: { level: 'info', get label() { return tx("Platform yönetimli") } },
    TenantManaged: { level: 'neutral', get label() { return tx("Tenant yönetimli") } },
  },
  delivery: {
    pending: { level: 'pending', get label() { return tx("Sırada") } },
    in_progress: { level: 'running', get label() { return tx("Gönderiliyor") } },
    sent: { level: 'safe', get label() { return tx("Gönderildi") } },
    failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    suppressed: { level: 'attention', get label() { return tx("Bastırıldı") } },
    cancelled: { level: 'neutral', get label() { return tx("İptal edildi") } },
  },
  backupHealth: {
    Healthy: { level: 'safe', get label() { return tx("Sağlıklı") } },
    Degraded: { level: 'attention', get label() { return tx("Dikkat gerektiren") } },
    Critical: { level: 'urgent', get label() { return tx("Kritik") } },
  },
  occurrence: {
    RunCreated: { level: 'safe', get label() { return tx("Yedekleme denemesi oluşturuldu") } },
    SkippedOverlap: { level: 'attention', get label() { return tx("Atlandı: önceki deneme sürüyor") } },
    MissedGraceExpired: { level: 'attention', get label() { return tx("Kaçırıldı: tolerans süresi doldu") } },
    MissedSuperseded: { level: 'neutral', get label() { return tx("Kaçırıldı: daha yeni zamanlama geçerli") } },
    JobDisabled: { level: 'neutral', get label() { return tx("Atlandı: iş kapalı") } },
    AdmissionDenied: { level: 'urgent', get label() { return tx("Başlatma reddedildi") } },
    SkippedNoChain: { level: 'attention', get label() { return tx("Atlandı: etkin yedek zinciri yok") } },
  },
  occurrenceReason: {
    run_created: { level: 'neutral', get label() { return tx("Zamanlanan yedekleme denemesi oluşturuldu.") } },
    active_run: { level: 'neutral', get label() { return tx("Önceki yedekleme denemesi sürüyordu ve iş çakışmaları atlıyor.") } },
    agent_unavailable: { level: 'neutral', get label() { return tx("Yedekleme bilgisayarı yanıt vermiyordu.") } },
    grace_elapsed: { level: 'neutral', get label() { return tx("Tolerans süresi içinde başlatılamadı.") } },
    superseded_by_later_occurrence: { level: 'neutral', get label() { return tx("Daha yeni bir zamanlama onun yerini aldı.") } },
    job_disabled: { level: 'neutral', get label() { return tx("İş kapalıydı.") } },
    schedule_disabled: { level: 'neutral', get label() { return tx("Zamanlama kapalıydı.") } },
    no_active_chain: { level: 'attention', get label() { return tx("Etkin bir yedek zinciri yok; yeni bir tam yedek gerekir.") } },
  },
  share: {
    Active: { level: 'safe', get label() { return tx("Aktif") } },
    Expired: { level: 'neutral', get label() { return tx("Süresi doldu") } },
    Revoked: { level: 'urgent', get label() { return tx("İptal edildi") } },
  },
  downloadAttempt: {
    Completed: { level: 'safe', get label() { return tx("Tamamlandı") } },
    Failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    Cancelled: { level: 'neutral', get label() { return tx("İptal edildi") } },
    Refused: { level: 'urgent', get label() { return tx("Reddedildi") } },
    Streaming: { level: 'running', get label() { return tx("İndiriliyor") } },
    Ready: { level: 'pending', get label() { return tx("Hazır") } },
    Preparing: { level: 'pending', get label() { return tx("Hazırlanıyor") } },
  },
  storageMove: {
    pending: { level: 'pending', get label() { return tx("Sırada bekliyor") } },
    copying: { level: 'running', get label() { return tx("Kopyalanıyor") } },
    verifying: { level: 'running', get label() { return tx("Doğrulanıyor") } },
    committing: { level: 'running', get label() { return tx("Bağlama geçiriliyor") } },
    cleaning: { level: 'running', get label() { return tx("Kaynak temizleniyor") } },
    completed: { level: 'safe', get label() { return tx("Tamamlandı") } },
    failed: { level: 'urgent', get label() { return tx("Başarısız") } },
  },
  storageMoveCleanup: {
    none: { level: 'neutral', get label() { return tx("Henüz başlamadı") } },
    pending: { level: 'pending', get label() { return tx("Bekliyor") } },
    deleting: { level: 'running', get label() { return tx("Siliniyor") } },
    failed: { level: 'urgent', get label() { return tx("Başarısız") } },
    done: { level: 'safe', get label() { return tx("Tamamlandı") } },
  },
} as const satisfies Record<string, Record<string, StatusMeta>>

export type StatusDomain = keyof typeof dictionary

export function statusMeta(domain: StatusDomain, status: string): StatusMeta {
  const entries: Record<string, StatusMeta> = dictionary[domain]
  return Object.hasOwn(entries, status) ? entries[status]! : { level: 'neutral', label: tx('Bilinmiyor') }
}

export function hasStatusLabel(domain: StatusDomain, status: string): boolean {
  return Object.hasOwn(dictionary[domain] as object, status)
}

export function statusLabel(domain: StatusDomain, status: string): string {
  return statusMeta(domain, status).label
}
