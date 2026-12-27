import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { RelativeTime } from '@/components/data/relative-time'
import { StatusBadge, type StatusBadgeVariant } from '@/components/ui/status-badge'
import { linkClass } from '@/components/ui/form-styles'
import type { Column } from '@/components/data/data-list'
import type { DataTableFacet } from '@/components/data/data-table'
import { SkippedFilesBadge } from '@/features/backups/skipped-files'
import { jobStatusLabel, type JobStatus } from './job-status'
import type { ProtectionRow } from '@/features/dashboard/protection'
import { compareDate, compareText } from '@/features/lists/compare'
import { tx } from '@/lib/i18n'
import { formatDateTime } from '@/lib/format'

export const statusFilters = { current: ['current'], attention: ['attention'], first: ['first'], running: ['running'], manual: ['manual'], inactive: ['paused'] } as const
export const statusFilterKeys = Object.keys(statusFilters) as (keyof typeof statusFilters)[]
export const statusVariant: Record<JobStatus, StatusBadgeVariant> = { revoked: 'neutral', attention: 'error', running: 'running', first: 'neutral', manual: 'neutral', paused: 'neutral', current: 'success' }

export const nextAt = ({ job }: ProtectionRow) => {
  const full = job.plan?.entries.find(entry => entry.backupType === 'Full')?.schedule
  return job.enabled && !job.agentRevoked && full?.enabled !== false ? job.nextOccurrenceAt ?? full?.nextOccurrenceAt : null
}

export const order = (by: (a: ProtectionRow, b: ProtectionRow) => number) => (a: ProtectionRow, b: ProtectionRow) =>
  a.job.agentRevoked !== b.job.agentRevoked ? (a.job.agentRevoked ? Infinity : -Infinity) : by(a, b)

export const comparators = {
  name: order((a, b) => compareText(a.job.name, b.job.name)),
  agent: order((a, b) => compareText(a.job.agentName, b.job.agentName)),
  last: order((a, b) => compareDate(a.lastSuccessAt, b.lastSuccessAt)),
  next: order((a, b) => compareDate(nextAt(a), nextAt(b))),
  created: order((a, b) => compareDate(a.job.createdAt, b.job.createdAt)),
}

export const statusLabel = (key: keyof typeof statusFilters) => key === 'inactive' ? tx('Pasif') : jobStatusLabel(statusFilters[key][0])

export const muted = (row: ProtectionRow, node: ReactNode) => row.job.agentRevoked ? <span className="text-muted-foreground">{node}</span> : node

export function jobDetails(row: ProtectionRow) {
  const { job } = row
  const isFileBackup = job.configuration.engine === 'file-system'
  return [
    { label: tx('İş kimliği'), value: job.id },
    { label: tx('Bilgisayar kimliği'), value: job.agentId },
    { label: isFileBackup ? tx('Kaynak') : tx('Veritabanı'), value: job.configuration.database || '-' },
    { label: isFileBackup ? tx('Kaynak türü') : tx('Veritabanı türü'), value: job.configuration.engine },
    ...(!isFileBackup ? [
      { label: tx('Sunucu'), value: job.configuration.host },
      { label: tx('Bağlantı noktası'), value: String(job.configuration.port) },
    ] : []),
    { label: tx('Zamanlama'), value: job.plan?.entries.find(entry => entry.backupType === 'Full')?.schedule.cronExpression ?? '-' },
    { label: tx('Oluşturulma zamanı'), value: formatDateTime(job.createdAt) },
  ]
}

export function statusFacet(scope: readonly ProtectionRow[], status: string, onChange: (value: string) => void): DataTableFacet {
  return {
    key: 'status', label: tx('Durum'), value: status, onChange,
    options: [
      { value: '', label: tx('Tümü'), count: scope.length },
      ...statusFilterKeys.map(key => ({ value: key, label: statusLabel(key), count: scope.filter(row => (statusFilters[key] as readonly JobStatus[]).includes(row.status)).length })),
    ],
  }
}

export function jobColumns({ base, listSearch, includeAgent }: { base: string; listSearch?: string; includeAgent: boolean }): Column<ProtectionRow>[] {
  return [
    { key: 'name', header: tx('Ad'), sortable: true, card: 'title', wrap: true, render: row => <Link className={`font-medium ${linkClass}`} state={{ listSearch }} to={`${base}/backup-jobs/${encodeURIComponent(row.job.id)}`}>{row.job.name}</Link> },
    { key: 'status', header: tx('Durum'), card: 'status', width: 'w-64', render: row => <span className="inline-flex flex-wrap items-center gap-1"><StatusBadge variant={statusVariant[row.status]}>{jobStatusLabel(row.status, row.percent)}</StatusBadge><SkippedFilesBadge skipped={row.job.lastRun?.status === 'Succeeded' ? row.skippedFiles : null} /></span> },
    ...(includeAgent ? [{ key: 'agent', header: tx('Bilgisayar'), sortable: true, render: (row: ProtectionRow) => muted(row, row.job.agentName ?? tx('Adsız bilgisayar')) }] : []),
    { key: 'database', header: tx('Kaynak'), render: row => muted(row, row.job.configuration.database || '-') },
    { key: 'last', header: tx('Son yedek'), sortable: true, render: row => muted(row, <RelativeTime value={row.lastSuccessAt} />) },
    { key: 'next', header: tx('Sonraki yedek'), sortable: true, render: row => muted(row, <RelativeTime value={nextAt(row)} />) },
    { key: 'created', header: tx('Oluşturulma'), sortable: true, render: row => muted(row, <RelativeTime value={row.job.createdAt} />) },
  ]
}
