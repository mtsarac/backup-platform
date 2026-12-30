import { apiRequest, tenantPath } from '@/lib/api/client'
import type { BackupJob, BackupJobInput, BackupJobUpdateInput } from './types'
import type { BackupJobHealth } from './health'
import type { BackupRun } from '@/features/backups/types'
import type { components } from '@/lib/api/generated'

export type HealthTimeline = components['schemas']['BackupHealthTimelineView']

const jobPath = (tenantId: string, id?: string) => tenantPath(tenantId, `backup-jobs${id ? `/${encodeURIComponent(id)}` : ''}`)
export const getBackupJobs = (tenantId: string, signal?: AbortSignal, includeArchived = false) => apiRequest<BackupJob[]>(`${jobPath(tenantId)}${includeArchived ? `?${new URLSearchParams({ includeArchived: 'true' })}` : ''}`, { signal })
export const getBackupJob = (tenantId: string, id: string, signal?: AbortSignal) => apiRequest<BackupJob>(jobPath(tenantId, id), { signal })
export const getBackupJobHealth = (tenantId: string, id: string, signal?: AbortSignal) => apiRequest<BackupJobHealth>(`${jobPath(tenantId, id)}/health`, { signal })
export const getRestorePoints = (tenantId: string, jobId: string, signal?: AbortSignal) => apiRequest<components['schemas']['RestorePointResolution']>(`${jobPath(tenantId, jobId)}/restore-points`, { signal })
export const getJobHistory = (tenantId: string, id: string, query: object, signal?: AbortSignal) => {
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(query)) if (value !== undefined && value !== null && value !== '') params.set(key, String(value))
  return apiRequest<components['schemas']['BackupJobHistoryPage']>(`${jobPath(tenantId, id)}/history?${params}`, { signal })
}
export function saveBackupJob(tenantId: string, input: BackupJobInput | BackupJobUpdateInput, id?: string, idempotencyKey?: string, version?: string | null) {
  const { plan, retention, enabled, ...rest } = input
  if (id) return apiRequest<BackupJob>(jobPath(tenantId, id), { method: 'PUT', json: { ...rest, ...(version != null ? { version } : {}) } })
  const wirePlan = plan ? { entries: plan.entries.map(entry => ({ backupType: entry.backupType, schedule: { enabled: entry.schedule.enabled, cronExpression: entry.schedule.cronExpression, timeZone: entry.schedule.timeZone, missedRunGraceSeconds: entry.schedule.missedRunGraceSeconds } })), ...(plan.confirmNextFullIsAnchor ? { confirmNextFullIsAnchor: true } : {}) } : undefined
  return apiRequest<BackupJob>(jobPath(tenantId), { method: 'POST', json: { ...rest, ...(enabled !== undefined ? { enabled } : {}), ...(retention !== undefined ? { retention } : {}), ...(wirePlan ? { plan: wirePlan } : {}) }, ...(idempotencyKey ? { headers: { 'Idempotency-Key': idempotencyKey } } : {}) })
}
export const changeBackupPlan = (tenantId: string, id: string, plan: NonNullable<BackupJobInput['plan']>, version?: string | null) => apiRequest<BackupJob>(`${jobPath(tenantId, id)}/plan`, { method: 'PUT', json: { ...plan, ...(version != null ? { version } : {}) } })
export const changeBackupRetention = (tenantId: string, id: string, retention: NonNullable<BackupJobInput['retention']>, version?: string | null) => apiRequest<BackupJob>(`${jobPath(tenantId, id)}/retention`, { method: 'PUT', json: { ...retention, ...(version != null ? { version } : {}) } })
export const setJobEnabled = (tenantId: string, id: string, enabled: boolean) => apiRequest<BackupJob>(`${jobPath(tenantId, id)}/${enabled ? 'enable' : 'disable'}`, { method: 'POST' })
export const startJobRun = (tenantId: string, id: string, key: string, backupType?: string) => apiRequest<BackupRun>(`${jobPath(tenantId, id)}/runs${backupType ? `?backupType=${encodeURIComponent(backupType)}` : ''}`, { method: 'POST', headers: { 'Idempotency-Key': key } })
export const archiveBackupJob = (tenantId: string, id: string) => apiRequest<void>(jobPath(tenantId, id), { method: 'DELETE' })
export const getHealthTimeline = (tenantId: string, signal?: AbortSignal) => apiRequest<HealthTimeline>(`${jobPath(tenantId)}/health-timeline?timeZone=${encodeURIComponent(Intl.DateTimeFormat().resolvedOptions().timeZone)}`, { signal })
