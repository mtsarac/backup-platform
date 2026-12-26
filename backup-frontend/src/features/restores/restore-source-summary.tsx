import { tx, useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import { StatusBadge } from '@/components/ui/status-badge'
import { TechnicalDetails } from '@/components/ui/technical-details'
import type { BackupArtifact } from '@/features/artifacts/types'
import { formatBytes, formatDateTime } from '@/lib/format'
import { storageProviderLabel } from '@/features/storage-connections/labels'
import { statusLabel } from '@/lib/status'

export function RestoreSourceSummary({ artifact, isPg, fileArchive = false }: { artifact: BackupArtifact; isPg: boolean; fileArchive?: boolean }) {
  useLanguage()
  const verified = artifact.replicas.filter((replica) => replica.verificationState === 'Verified' && replica.usable).length
  const sourceLabel = fileArchive
    ? (artifact.jobName || artifact.databaseName || tx('Bilinmeyen dosya kaynağı'))
    : (artifact.databaseName ?? tx('Bilinmeyen veritabanı'))
  return <>
    <Card as="section" tone="subtle" aria-label={tx("Yedek dosyası bilgisi")} className="space-y-1 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2 font-medium">
        <span className="min-w-0 break-words">{tx("Yedek dosyası:")}{' '}{sourceLabel} · {formatBytes(artifact.sizeBytes)} · {formatDateTime(artifact.createdAt)}</span>
        <StatusBadge status={artifact.state} />
      </div>
      <div className="flex flex-wrap items-start justify-between gap-x-6">
      <p className="text-muted-foreground">{verified > 1 ? tx('{0} kopyanın bütünlüğü doğrulandı.', { '0': verified }) : verified === 1 ? tx('Kopyanın bütünlüğü doğrulandı.') : tx('Bütünlüğü doğrulanmış bir kopya yok.')}</p>
      {isPg && <p>{tx('Yedek, seçtiğiniz veritabanına geri yüklenir. Mevcut bir veritabanının üzerine yazmak için ayrıca onay istenir.')}</p>}
      <TechnicalDetails items={[
        { label: tx('Yedek dosyası kimliği'), value: artifact.id },
        ...(artifact.backupType ? [{ label: tx('Yedek türü'), value: statusLabel('backupType', artifact.backupType) }] : []),
        { label: tx('Kopyalar'), value: artifact.replicas.map((r) => `${storageProviderLabel(r.storageProvider)} (${statusLabel('general', r.status)})`).join(', ') },
      ]}>
        {isPg && <div><p className="font-medium text-foreground">{tx("PostgreSQL Full Restore")}</p><p className="text-muted-foreground">{tx("Yalnızca güvendiğiniz platform arşivlerini geri yükleyin: pg_restore içindeki SQL, fonksiyonlar ve extension işlemleri hedefte superuser olarak çalışabilir. SHA-256 byte bütünlüğünü doğrular, kaynak SQL'in güvenliğini doğrulamaz. pg_dump cluster rollerini yedeklemez; hedef superuser kimlik bilgisi, kaynak sahiplikleri/ACL için gereken roller ve extension paketleri hazır olmalıdır. Hedef sürümü hem kaynak hem pg_dump sürümüyle aynı veya daha yeni olmalıdır. Önce geçici Database'e geri yüklenir, sonra hedef adı değiştirilir. Onaylı üzerine yazmada eski Database bağlantıları kapalı bp_old_* adıyla kurtarma için korunur; kontrol ve temizliği operatör yapmalıdır. WAL/PITR desteklenmez.")}</p></div>}
      </TechnicalDetails>
      </div>
    </Card>
  </>
}
