import { currentLocale, tx, useLanguage } from '@/lib/i18n'
import { StatusBadge } from '@/components/ui/status-badge'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import type { BackupRun } from './types'
import { formatBytes } from '@/lib/format'

export function SizeAnomalyBadge({ run }: { run: BackupRun }) {
  useLanguage()
  if (!isFeatureEnabled('sizeAnomaly')) return null
  if (run.sizeAnomalyStatus === 'SizeAnomalyWarning') return <StatusBadge variant="warning">{tx('Boyut anomalisi')}</StatusBadge>
  if (run.sizeAnomalyStatus === 'BaselinePending') return <StatusBadge variant="pending">{tx('Boyut baz çizgisi bekleniyor')}</StatusBadge>
  return null
}

export function SizeAnomalyComparison({ run }: { run: BackupRun }) {
  useLanguage()
  if (!isFeatureEnabled('sizeAnomaly')) return null
  if (run.sizeAnomalyBaselineBytes == null || run.sizeAnomalyDeviationRatio == null) return null
  const deviation = run.sizeAnomalyDeviationRatio.toLocaleString(currentLocale(), { style: 'percent', maximumFractionDigits: 1, signDisplay: 'always' })
  return <p className="whitespace-normal text-sm text-muted-foreground">{tx('Geçmiş ortalama: {0} · Sapma: {1}', { '0': formatBytes(run.sizeAnomalyBaselineBytes), '1': deviation })}</p>
}
