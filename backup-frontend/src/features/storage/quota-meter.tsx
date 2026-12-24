import { tx, useLanguage } from '@/lib/i18n'
import { ProgressBar } from '@/components/data/progress-bar'
import { progressFill } from '@/components/data/progress-tone'
import { cn } from '@/lib/utils'
import { allocatedPercent } from './format'
import type { QuotaState } from './types'
import { formatBytes, formatPercent } from '@/lib/format'

const toneByState = { Normal: 'success', Warning: 'warning', Critical: 'error', OverQuota: 'error', Unlimited: 'primary' } as const satisfies Record<QuotaState, string>

export function QuotaMeter({ usedBytes, reservedBytes, limitBytes, state, label = tx('Depolama kullanımı') }: {
  usedBytes: number; reservedBytes: number; limitBytes: number | null; state: QuotaState; label?: string
}) {
  useLanguage()
  const percent = allocatedPercent(usedBytes, reservedBytes, limitBytes)
  if (limitBytes === null || percent === null) {
    return <p className="text-sm text-muted-foreground">{limitBytes === 0
      ? tx("Kota 0; yeni yedekleme başlatılamaz.")
      : tx("Limit tanımlı değil; kullanım izleniyor ancak doluluk oranı hesaplanamaz.")}</p>
  }
  const committed = Math.max(0, usedBytes) + Math.max(0, reservedBytes)
  const scale = Math.max(limitBytes, committed)
  const usedWidth = (Math.max(0, usedBytes) / scale) * 100
  const reservedWidth = (Math.max(0, reservedBytes) / scale) * 100
  const fill = progressFill[toneByState[state]]
  return <div className="space-y-1.5">
    <ProgressBar label={label} value={usedWidth} reserved={reservedWidth} now={percent} tone={toneByState[state]} className="h-3"
      valueText={tx("{0} / {1} ayrılmış ({2})", { "0": formatBytes(committed), "1": formatBytes(limitBytes), "2": formatPercent(percent, { maximumFractionDigits: 0 }) })} />
    <div className="flex flex-wrap gap-x-4 gap-y-1 text-sm text-muted-foreground">
      <span className="inline-flex items-center gap-1.5"><span className={cn('size-2 rounded-sm', fill)} aria-hidden="true" />{tx("Kullanılan")}</span>
      <span className="inline-flex items-center gap-1.5"><span className={cn('size-2 rounded-sm opacity-45', fill)} aria-hidden="true" />{tx("Rezerve")}</span>
    </div>
  </div>
}
