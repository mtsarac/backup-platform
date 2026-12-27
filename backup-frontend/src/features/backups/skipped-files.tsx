import { StatusBadge } from '@/components/ui/status-badge'
import { formatNumber } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import type { components } from '@/lib/api/generated'

type SkippedFiles = components['schemas']['BackupSkippedFilesView']

export function skippedFilesLabel(count: number): string {
  return tx('{0} dosya alınamadı', { '0': formatNumber(count) })
}
export function SkippedFilesBadge({ skipped }: { skipped?: SkippedFiles | null }) {
  useLanguage()
  if (!skipped || skipped.count <= 0) return null
  return <span className="inline-flex flex-wrap items-center gap-1">
    <StatusBadge variant="warning">{tx('Uyarılı')}</StatusBadge>
    <span className="text-xs text-muted-foreground">{skippedFilesLabel(skipped.count)}</span>
  </span>
}

const reasons: Record<string, () => string> = {
  AccessDenied: () => tx('Okuma izni yok'),
  Locked: () => tx('Başka bir program kullanıyor'),
  Vanished: () => tx('Yedekleme sırasında silindi'),
  Changed: () => tx('Yedekleme sırasında değişti'),
  InvalidName: () => tx('Dosya adı arşive uygun değil'),
  FolderAccessDenied: () => tx('Klasörün tamamı alınamadı'),
  Other: () => tx('Okunamadı'),
}

export function SkippedFilesList({ skipped }: { skipped?: SkippedFiles | null }) {
  useLanguage()
  if (!skipped || skipped.count <= 0) return null
  const remaining = Math.max(0, skipped.count - skipped.items.length)
  return <div className="space-y-1 text-sm">
    <p className="font-medium">{skippedFilesLabel(skipped.count)}</p>
    <ul className="space-y-0.5 text-muted-foreground">
      {skipped.items.map(item => <li key={`${item.path}:${item.reason}`} className="break-words">{item.path} - {(reasons[item.reason] ?? (() => tx('Okunamadı')))()}</li>)}
    </ul>
    {remaining > 0 && <p className="text-xs text-muted-foreground">{tx('ve {0} dosya daha', { '0': formatNumber(remaining) })}</p>}
  </div>
}
