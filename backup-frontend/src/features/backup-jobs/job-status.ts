import { tx } from '@/lib/i18n'
import type { BackupJob } from './types'
import type { BackupJobHealth } from './health'
import { formatPercent } from '@/lib/format'
import { canRetryRun } from '@/features/backups/presentation'

export type JobStatus = 'revoked' | 'attention' | 'running' | 'first' | 'manual' | 'paused' | 'current'

export interface JobStatusInput {
  job: Pick<BackupJob, 'enabled' | 'plan' | 'agentRevoked' | 'lastRun'>
  health: BackupJobHealth
  failedRecently: boolean
  hasSucceeded: boolean
  offline: boolean
  running: boolean
}

const scheduleReasons = ['backup_missing', 'backup_stale', 'schedule_unavailable', 'capacity_warning', 'capacity_unavailable']

export function jobStatus({ job, health, failedRecently, hasSucceeded, offline, running }: JobStatusInput): JobStatus {
  if (job.agentRevoked) return 'revoked'
  const first = !hasSucceeded && !failedRecently
  const full = job.plan?.entries.find(entry => entry.backupType === 'Full')?.schedule
  const paused = !job.enabled
  const manual = !full || !full.enabled
  const lostPoints = Object.values(health.factors).filter(factor => factor.score < factor.maxScore).map(factor => factor.reason)
  const problem = health.state !== 'Healthy' && (paused || manual ? lostPoints.some(reason => !scheduleReasons.includes(reason)) : true)
  const lastFailed = manual && job.lastRun != null && canRetryRun(job.lastRun.status)
  if (offline || (!first && (problem || lastFailed))) return 'attention'
  if (running) return 'running'
  if (first) return 'first'
  if (paused) return 'paused'
  if (manual && job.lastRun?.status !== 'Succeeded') return 'manual'
  return 'current'
}

export const jobStatusLevel = { revoked: 'neutral', attention: 'urgent', running: 'running', first: 'neutral', manual: 'neutral', paused: 'neutral', current: 'safe' } as const

export function jobStatusLabel(status: JobStatus, percent?: number | null): string {
  switch (status) {
    case 'revoked': return tx('Bilgisayar iptal edildi')
    case 'attention': return tx('Dikkat gerekiyor')
    case 'running': return percent == null ? tx('Çalışıyor') : tx('Çalışıyor {0}', { '0': formatPercent(percent, { maximumFractionDigits: 0 }) })
    case 'first': return tx('İlk yedek bekleniyor')
    case 'manual': return tx('Elle çalışır')
    case 'paused': return tx('Durduruldu')
    case 'current': return tx('Güncel')
  }
}
