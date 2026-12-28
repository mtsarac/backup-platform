import { tx } from '@/lib/i18n'
import { formatDateTime } from '@/lib/format'
import { ApiError } from '@/lib/api/client'
import { withinRange } from '@/features/lists/day-range'
import type { TechnicalItem } from '@/components/ui/technical-details'
import type { RestoreCleanup, RestoreMode, RestorePreCheckItem, RestoreStatus, RestoreTargetState, RestoreView } from './types'

export const restoreStatuses: readonly RestoreStatus[] = ['Pending', 'Leased', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'AgentLost']
export function isActiveRestore(status: string): boolean { return ['Pending', 'Leased', 'Running'].includes(status) }
export function restoreInDateRange(restore: Pick<RestoreView, 'createdAt'>, from: string, to: string): boolean { return withinRange(restore.createdAt, from, to) }
export function canCancelRestore(status: string, cancellationRequestedAt?: string | null): boolean { return isActiveRestore(status) && !cancellationRequestedAt }
export function restoreModeLabel(mode: RestoreMode): string { return mode === 'NewDatabase' ? tx('Yeni Database') : tx('Mevcut Database üzerine yaz') }
export function targetStateLabel(state?: RestoreTargetState | null, files = false): string {
  const labels: Record<RestoreTargetState, string> = { NotModified: files ? tx('Hedef dosyalar değiştirilmedi') : tx('Hedef veritabanı değiştirilmedi'), Online: tx('Çevrimiçi'), PartiallyRestored: tx('Kısmen geri yüklendi'), Unknown: tx('Bilinmiyor') }
  return state ? labels[state] : tx('Henüz bildirilmedi')
}
export function targetStateDescription(state?: RestoreTargetState | null, mode?: RestoreMode): string {
  switch (state) {
    case 'NotModified': return tx('Hedef veritabanı değiştirilmedi. Bu, veritabanının sağlığının kontrol edildiği anlamına gelmez.')
    case 'Online': return tx('Yedekleme bilgisayarı, geri yüklenen veritabanının çalışır durumda olduğunu bildirdi.')
    case 'PartiallyRestored': return mode === 'NewDatabase'
      ? tx('Yeni veritabanı oluşturuldu ama geri yükleme tamamlanmadı. Veritabanı hasarlı veya eksik olabilir; mevcut veritabanlarına dokunulmadı. Elle müdahale gerekebilir.')
      : tx('Hedef değiştirildi ama geri yükleme tamamlanmadı. Veritabanı hasarlı veya eksik olabilir; üzerine yazılan eski içerik kaybolmuş olabilir. Elle müdahale gerekebilir.')
    case 'Unknown': return tx('Yedekleme bilgisayarı veritabanının durumunu belirleyemedi. Veritabanını sağlıklı saymayın; elle kontrol edin.')
    default: return tx('Veritabanının durumu henüz bildirilmedi. İşlemin durumundan veritabanının sağlığı anlaşılamaz.')
  }
}
export function restoreStageLabel(stage?: string | null): string {
  const labels: Record<string, string> = {
    Preparing: tx('Hazırlanıyor'), DownloadingArtifact: tx('Artifact aktarılıyor'), VerifyingChecksum: tx('Checksum doğrulanıyor'),
    InspectingBackup: tx('Backup inceleniyor'), PreparingTarget: tx('Hedef hazırlanıyor'), Restoring: tx('Geri yükleniyor'),
    Finalizing: tx('Tamamlanıyor'), Verifying: tx('Geri yüklenen Database doğrulanıyor'), CleaningUp: tx('Geçici Database kaldırılıyor'), Completed: tx('Tamamlandı'), Failed: tx('Başarısız'), Cancelled: tx('İptal edildi'),
  }
  return stage ? labels[stage] ?? tx('Bildirilen aşama tanınmıyor') : tx('Henüz ilerleme bildirilmedi')
}
export function safeRestoreCode(code?: string | null): string { return code && /^[A-Za-z0-9_.-]{1,80}$/.test(code) ? code : '-' }
const databaseStates = ['ONLINE', 'RESTORING', 'RECOVERING', 'RECOVERY_PENDING', 'SUSPECT', 'EMERGENCY', 'OFFLINE', 'COPYING', 'OFFLINE_SECONDARY']
export function restoreWarningText(warning: { code: string; message?: string | null }): string | undefined {
  if (warning.code === 'ready-restore' && warning.message) return tx('Dosyalar şu klasörde: {0}', { '0': warning.message })
  if (warning.code === 'restored-to-end-of-log') {
    const time = warning.message?.match(/(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}:\d{2}) UTC/)
    if (time) return tx('Kaynak sunucunun saati seçilen zamana yakın bir anda değişti; bu yüzden son işlem günlüğü sonuna kadar geri yüklendi. Veriler {0} tarihine kadar geliyor.', { '0': formatDateTime(`${time[1]}T${time[2]}Z`) })
  }
  if (warning.code === 'clock-changed-near-chosen-time') {
    const minutes = warning.message?.match(/(\d+) minutes/)
    if (minutes) return tx('Kaynak sunucunun saati seçilen zamana yakın bir anda değişti; bu yüzden veriler seçilen zamandan en fazla {0} dakika sonrasını içerebilir.', { '0': minutes[1] })
  }
  return undefined
}
export function databaseStateLabel(state?: string | null): string {
  const key = state?.toUpperCase()
  return key && databaseStates.includes(key) ? tx(key) : tx('Bilinmiyor')
}
export function restoreProgressPercent(value?: number | null): number | undefined {
  return value != null && Number.isFinite(value) ? Math.max(0, Math.min(100, value)) : undefined
}
export function verificationCheckLabel(checkId: string): string {
  const labels: Record<string, string> = { 'database-online': tx('Database çevrimiçi'), integrity: tx('Bütünlük kontrolü'), 'data-readable': tx('Veri okunabilir') }
  return labels[checkId] ?? safeRestoreCode(checkId)
}
export function verificationCleanupText(cleanup: RestoreCleanup): string {
  if (cleanup.state === 'Completed') return tx('Geçici Database kaldırıldı')
  if (cleanup.needsAttention) return tx('Kaldırma dikkat gerektiriyor')
  if (cleanup.attempts === 0) return tx("Kaldırma bekliyor, otomatik yeniden denenecek")
  return tx("Kaldırma bekliyor, otomatik yeniden denenecek (deneme {0})", { "0": cleanup.attempts })
}
export function precheckLabel(checkId: string): string {
  const labels: Record<string, string> = {
    'server.reachable': tx('Sunucuya erişim'), 'server.authentication': tx('Sunucu girişi'), 'server.instance': tx('Sunucu örneği'),
    'database.exists': tx('Hedef veritabanı durumu'), 'database.state': tx('Veritabanı durumu'), 'permission.restore': tx('Geri yükleme izni'),
    'restore.target-server': tx('Hedef sunucu bilgisi'), 'restore.database-name': tx('Veritabanı adı'), 'restore.target-protected': tx('Hedef koruması'),
    'restore.target-sessions': tx('Hedefteki açık bağlantılar'), 'restore.target-directories': tx('Hedef klasörler'), 'restore.disk-space': tx('Disk alanı'),
    'restore.backup-type': tx('Yedek türü'), 'restore.version-compatibility': tx('Sunucu sürümü uyumu'), 'restore.edition-compatibility': tx('Sunucu sürüm türü uyumu'),
    'restore.target-relation': tx('Hedef ile yedeğin ilişkisi'), 'restore.file-types': tx('Dosya türleri'), 'restore.file-mapping': tx('Dosya yerleşimi'),
    'staging.agent-access': tx('Geçici klasöre yazma erişimi'), 'staging.disk-space': tx('Geçici klasör alanı'), 'staging.path-format': tx('Geçici klasör yolu'),
    'staging.server-writable': tx('Sunucunun geçici klasöre yazması'), 'staging.mapping': tx('Geçici klasörün sunucuyla paylaşımı'),
    'source.key': tx('Yedek anahtarı'), 'source.storage': tx('Yedeğin depolaması'), 'source.replica': tx('Yedek kopyası'),
    'file-system.source': tx('Dosya kaynağı'),
    'file-system.target-writable': tx('Hedef klasör yazma izni'),
    'postgres.tools': tx('pg_restore aracı'), 'postgres.restore': tx('PostgreSQL geri yükleme ön kontrolü'), 'postgres.restore-plan': tx('Geri yükleme planı'),
    'postgres.restore-permission': tx('Geri yükleme izni'), 'postgres.target': tx('Hedef veritabanı ve mod'), 'postgres.archive-compatibility': tx('Yedek arşivi uyumu'),
    'postgres.verification-scope': tx('Doğrulama kapsamı'), 'postgres.archive-trust': tx('Yedek arşivinin güvenilirliği'), 'postgres.roles': tx('Rol tanımları'),
  }
  return Object.hasOwn(labels, checkId) ? labels[checkId]! : tx('Diğer kontrol ({0})', { '0': safeRestoreCode(checkId) })
}
export function precheckWarningText(item: { reasonCode: string; message: string }): string {
  const texts: Record<string, string> = {
    'role-definitions-not-in-archive': tx('Rol tanımları yedeğe dahil değildir. Nesne sahibi ve ACL rollerinin hedef sunucuda önceden bulunması gerekir; eksik rol varsa geri yükleme yayımlanmadan önce güvenli biçimde başarısız olur. Sahiplik ve ACL bilgileri sessizce atılmaz.'),
    'trusted-archive-required': tx('Yalnızca güvenilir platform yedeklerini geri yükleyin: arşivdeki şema SQL’i, işlevler ve eklentiler geri yükleme girişinin yetkileriyle çalışır.'),
    'ownership-not-preserved': tx('Doğrulama geri yüklemesi nesne sahiplerini, ACL’leri ve veritabanı ayarlarını bilerek korumaz; yalnızca süper kullanıcının oluşturabildiği eklentiler geri yüklemeyi hemen başarısız kılar.'),
    'staging-space-unknown': tx('Geçici klasörün boş alanı belirlenemedi.'),
    'server-version-unknown': tx('Hedef sunucunun SQL Server sürümü okunamadı; sürüm uyumluluğu doğrulanamıyor.'),
    'target-protection-unknown': tx('SQL Server hedef veritabanının kullanılabilirlik grubu veya yansıtma oturumuna ait olup olmadığını bildirmedi; geri yükleme sırasında anlaşılacak.'),
    'database-single-user': tx('Veritabanı SINGLE_USER modunda; tek bağlantıyı başka bir oturum tutuyorsa geri yükleme başarısız olur.'),
    'database-restricted-user': tx('Veritabanı RESTRICTED_USER modunda.'),
    'database-restoring': tx('Veritabanı RESTORING durumunda (örneğin yarım kalmış bir geri yüklemeden sonra); üzerine yazılacak.'),
    'database-offline': tx('Veritabanı çevrimdışı; üzerine yazılacak.'),
    'database-recovery-pending': tx('Veritabanı kurtarma bekliyor; üzerine yazılacak.'),
    'database-suspect': tx('Veritabanı şüpheli olarak işaretli; üzerine yazılacak.'),
    'database-emergency': tx('Veritabanı acil durum modunda; üzerine yazılacak.'),
    'sessions-unknown': tx('SQL Server açık oturumları bildirmedi (VIEW SERVER STATE gerekir); oturum varsa geri yükleme başarısız olabilir veya oturumlar kesilebilir.'),
    'sessions-will-be-terminated': tx('Veritabanına bağlı başka oturumlar var; bağlantıları kesilecek ve açık işlemleri geri alınacak.'),
    'restore-permission-unknown': tx('SQL Server girişin bu veritabanını geri yükleyip yükleyemeyeceğini bildirmedi; geri yükleme sırasında anlaşılacak.'),
    'target-directories-unknown': tx('SQL Server varsayılan veri ve günlük klasörlerini bildirmedi; yedek planlanırken belirlenecek.'),
    'target-directories-fallback': tx('SQL Server varsayılan klasörlerini bildirmiyor; master veritabanı dosyalarının klasörü kullanılacak.'),
    'disk-space-unknown': tx('SQL Server veri biriminin boş alanını bildirmedi (VIEW SERVER STATE gerekir); alan denetimi yedek planlanırken yinelenir.'),
    'backup-version-unknown': tx('Yedeğin veya hedefin SQL Server sürümü okunamadı; sürüm uyumluluğu doğrulanamıyor.'),
    'backup-from-newer-build': tx('Yedek, hedefin çalıştırdığından daha yeni bir SQL Server yapısından geliyor; veritabanı o güncellemeyle gelen bir özelliği kullanıyorsa geri yükleme başarısız olabilir.'),
    'backup-version-old': tx('Yedek SQL Server 2008’den eski bir sürümle alınmış; hedef onu geri yükleyemeyebilir.'),
    'edition-compatibility-unknown': tx('Hedef sürüm, yedeğin kullanabileceği tüm Enterprise özelliklerini desteklemiyor; SQL Server bunu geri yükleme sırasında denetler, önceden doğrulanamaz.'),
    'target-relation-unknown': tx('Mevcut veritabanının bu yedeğin veritabanından oluşturulup oluşturulmadığı belirlenemedi.'),
    'target-unrelated-to-backup': tx('Mevcut veritabanı yedeklenen veritabanıyla ilişkili değil (farklı aile GUID’i); üzerine yazma onaylandığı için değiştirilecek.'),
  }
  return Object.hasOwn(texts, item.reasonCode) ? texts[item.reasonCode]! : tx('Bu kontrol bir uyarı bildirdi; teknik ayrıntıları inceleyin.')
}
export function describeStartFailure(error: unknown) {
  if (error == null || error instanceof ApiError) return error ?? undefined
  return {
    what: tx('Geri yükleme başlatılamadı.'),
    dataImpact: tx('Geri yüklemenin başlayıp başlamadığını geri yükleme listesinden kontrol edin.'),
    action: tx('Aynı işlemi tekrar deneyin; yeniden denemeler ikinci bir geri yükleme oluşturmaz.'),
  }
}
const checkSeverity: Record<string, number> = { Skipped: 0, Passed: 1, Warning: 2, Failed: 3 }
export function dedupeChecks(items: RestorePreCheckItem[]): RestorePreCheckItem[] {
  const worst = new Map<string, RestorePreCheckItem>()
  for (const item of items) { const kept = worst.get(item.checkId); if (!kept || checkSeverity[item.status]! > checkSeverity[kept.status]!) worst.set(item.checkId, item) }
  return [...worst.values()]
}

export function technicalChecks(items: RestorePreCheckItem[]): TechnicalItem[] {
  const seen = new Map<string, number>()
  return items.map((item) => {
    const count = (seen.get(item.checkId) ?? 0) + 1
    seen.set(item.checkId, count)
    return { label: count > 1 ? `${item.checkId} (${count})` : item.checkId, value: [item.status, safeRestoreCode(item.reasonCode), item.message].filter(Boolean).join(' · ') }
  })
}

export function checkResultLabel(status: string): string {
  switch (status) {
    case 'Passed': return tx('Geçti')
    case 'Warning': return tx('Uyarı')
    case 'Failed': return tx('Başarısız')
    default: return tx('Atlandı')
  }
}
