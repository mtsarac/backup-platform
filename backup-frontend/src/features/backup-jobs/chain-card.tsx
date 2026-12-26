import { type components } from '@/lib/api/generated'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { statusLabel } from '@/lib/status'
import { Notice } from '@/components/ui/notice'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { planEntry, backupTypeOrder, type BackupJob } from './types'

type Resolution = components['schemas']['RestorePointResolution']
type Path = Resolution['paths'][number]
export type ChainRange = { earliestAt: string; latestAt: string }

export function activeChainPath(job: BackupJob, resolution?: Resolution): Path | undefined {
  const anchor = job.chain?.anchorArtifactId
  return anchor ? resolution?.paths.find(path => path.anchorArtifactId === anchor) : undefined
}

export function chainCountsByType(job: BackupJob, resolution?: Resolution) {
  const path = activeChainPath(job, resolution)
  if (!path) return null
  return backupTypeOrder.map(type => ({ type, count: path.members.filter(member => member.backupType === type).length }))
}

export function chainRanges(path?: Path): ChainRange[] {
  if (!path) return []
  let start = path.earliestAt
  const ranges: ChainRange[] = []
  for (const gap of [...path.excludedRanges].sort((a, b) => a.fromAt.localeCompare(b.fromAt))) {
    if (gap.fromAt > start) ranges.push({ earliestAt: start, latestAt: gap.fromAt < path.latestAt ? gap.fromAt : path.latestAt })
    if (gap.toAt > start) start = gap.toAt
    if (start >= path.latestAt) return ranges
  }
  if (start <= path.latestAt) ranges.push({ earliestAt: start, latestAt: path.latestAt })
  return ranges
}

export function ChainCard({ job, resolution }: { job: BackupJob; resolution?: Resolution }) {
  useLanguage()
  const chain = job.chain
  const window = job.restorableWindow
  const path = activeChainPath(job, resolution)
  const counts = chainCountsByType(job, resolution)
  const ranges = chainRanges(path)
  const anchorAt = path?.members.find(member => member.backupType === 'Full')?.at
  const brokenReason = window?.brokenReason ?? chain?.brokenReason
  const copyOnly = job.configuration.copyOnly
  const paused = !chain && Boolean(planEntry(job, 'Differential')?.schedule.enabled || planEntry(job, 'TransactionLog')?.schedule.enabled)
  const copyOnlyBlocked = Boolean(copyOnly && (planEntry(job, 'Differential')?.schedule.enabled || planEntry(job, 'TransactionLog')?.schedule.enabled))
  const state = chain ? statusLabel('chainState', chain.admissionState) : tx('Henüz tam yedek yok')
  const single = ranges.length === 1 && ranges[0]!.earliestAt === ranges[0]!.latestAt
  const rangeText = ranges.length === 0 ? '-' : ranges.length === 1
    ? `${formatDateTime(ranges[0]!.earliestAt)}${single ? '' : ` – ${formatDateTime(ranges[0]!.latestAt)}`}${path?.latestIsConservative ? ` (${tx('son uç tahmini')})` : ''}`
    : `${tx('{0} aralık', { '0': String(ranges.length) })} · ${formatDateTime(ranges[0]!.earliestAt)} – ${formatDateTime(ranges[ranges.length - 1]!.latestAt)}`
  return <Section title={tx('Yedekleme zinciri')} actions={<StatusBadge level={chain ? (chain.admissionState === 'Active' ? 'safe' : chain.admissionState === 'Broken' ? 'urgent' : 'neutral') : 'neutral'}>{state}</StatusBadge>}>
    <div className="space-y-1.5">
      <SettingRows>
        <SettingRow className="py-1.5" name={tx('Temel tam yedek')} value={formatDateTime(anchorAt)} />
        <SettingRow className="py-1.5" name={tx('Geri yüklenebilir aralık')} value={rangeText} />
        <SettingRow className="py-1.5" name={tx('Zincir üyeleri')} value={counts?.some(item => item.count > 0) ? counts.map(item => `${statusLabel('backupType', item.type)}: ${item.count}`).join(' · ') : '-'} />
        {copyOnly && <SettingRow className="py-1.5" name={tx('Kopya yedeği')} value={tx('Bağımsız kopya')} />}
      </SettingRows>
      {brokenReason && <Notice className="py-2" tone="warning" title={tx('Zincir koptu')}>
        {failureMessage(brokenReason)} {tx('Zinciri yeniden kurmak için yeni bir tam yedek alın.')}
      </Notice>}
      {chain?.admissionState === 'Closed' && <Notice className="py-2" tone="warning">{tx('Zincir kapandı. Bu iş bu zincire yeni yedek eklemez; yeni zincir için tam yedek alın.')}</Notice>}
      {paused && <Notice className="py-2" tone="warning">{tx('Tam yedek olmadan fark ve işlem günlüğü zamanlamaları çalışmaz; önce tam yedek alın.')}</Notice>}
      {copyOnlyBlocked && <Notice className="py-2" tone="warning">{failureMessage('chain_copy_only')}</Notice>}
    </div>
  </Section>
}

