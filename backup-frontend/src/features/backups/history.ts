import { currentLocale, tx } from '@/lib/i18n'
import type { BackupArtifact } from '@/features/artifacts/types'
import type { RestoreView } from '@/features/restores/types'
import type { BackupRun } from './types'

export type HistoryKind = 'backup' | 'restore'

export interface HistoryEntry {
  key: string
  kind: HistoryKind
  id: string
  title: string
  computer: string
  status: string
  at: string
  startedAt: string | null
  completedAt: string | null
  sizeBytes: number | null
  run?: BackupRun
  restore?: RestoreView
  artifact?: BackupArtifact
}

function backupArtifact(run: BackupRun): BackupArtifact | undefined {
  return [...run.attempts].reverse().flatMap((attempt) => attempt.artifacts)[0]
}

export function toHistoryEntries(
  runs: readonly BackupRun[],
  restores: readonly RestoreView[],
  computerName: (agentId: string) => string | undefined,
  jobName: (jobId: string) => string | undefined,
): HistoryEntry[] {
  const backups: HistoryEntry[] = runs.map((run) => {
    const artifact = backupArtifact(run)
    return {
      key: `backup:${run.id}`,
      kind: 'backup',
      id: run.id,
      title: run.jobName ?? jobName(run.jobId) ?? tx('Yedekleme işi'),
      computer: run.agentName ?? computerName(run.agentId) ?? tx('Yedekleme bilgisayarı'),
      status: run.status,
      at: run.createdAt,
      startedAt: run.startedAt,
      completedAt: run.completedAt,
      sizeBytes: run.status === 'Succeeded' && artifact ? artifact.sizeBytes : null,
      run,
      artifact,
    }
  })
  const restoreEntries: HistoryEntry[] = restores.map((restore) => ({
    key: `restore:${restore.id}`,
    kind: 'restore',
    id: restore.id,
    title: restore.databaseName,
    computer: computerName(restore.agentId) ?? tx('Yedekleme bilgisayarı bulunamadı'),
    status: restore.status,
    at: restore.createdAt,
    startedAt: restore.startedAt,
    completedAt: restore.completedAt,
    sizeBytes: null,
    restore,
  }))
  return [...backups, ...restoreEntries]
}

function durationSeconds(entry: HistoryEntry): number {
  const start = entry.startedAt ?? entry.at
  if (!start || !entry.completedAt) return -1
  return (Date.parse(entry.completedAt) - Date.parse(start)) / 1000
}

export function sortHistoryEntries(entries: readonly HistoryEntry[], key: string, direction: 'asc' | 'desc'): HistoryEntry[] {
  const collator = new Intl.Collator(currentLocale())
  const value = (entry: HistoryEntry): string | number => {
    if (key === 'jobName') return entry.title
    if (key === 'status') return entry.status
    if (key === 'size') return entry.sizeBytes ?? -1
    if (key === 'duration') return durationSeconds(entry)
    if (key === 'startedAt') return entry.startedAt ?? entry.at
    return entry.at
  }
  return [...entries].sort((a, b) => {
    const left = value(a)
    const right = value(b)
    const compared = typeof left === 'string' && typeof right === 'string' ? collator.compare(left, right) : Number(left) < Number(right) ? -1 : Number(left) > Number(right) ? 1 : 0
    return direction === 'asc' ? compared : -compared
  })
}

export function historyDayKey(value: string): string {
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return ''
  const pad = (part: number) => String(part).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

export function groupHistoryByDay(entries: readonly HistoryEntry[]): { dayKey: string; entries: HistoryEntry[] }[] {
  const groups = new Map<string, HistoryEntry[]>()
  for (const entry of entries) {
    const dayKey = historyDayKey(entry.at)
    groups.set(dayKey, [...(groups.get(dayKey) ?? []), entry])
  }
  return [...groups.entries()].map(([dayKey, group]) => ({
    dayKey,
    entries: group.sort((a, b) => Date.parse(b.at) - Date.parse(a.at)),
  })).sort((a, b) => b.dayKey.localeCompare(a.dayKey))
}
