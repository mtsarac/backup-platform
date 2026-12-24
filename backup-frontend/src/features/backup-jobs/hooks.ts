import { useRef } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { initialValues, type JobValues } from './job-form-values'
import { assertUntouched } from './save-section'
import { ApiError } from '@/lib/api/client'
import { isUncertainError, pendingKeys } from '@/lib/idempotency-key'
import { getBackupJob, getBackupJobs, getJobHistory, getRestorePoints, saveBackupJob, setJobEnabled, startJobRun } from './api'
import { usePlanAccess } from '@/features/subscription/plan-access'
import { isActiveRun } from '@/features/backups/presentation'
import type { BackupJob, BackupJobInput, Plan } from './types'
import { useVisibleTab } from '@/hooks/use-visible-tab'
import { saveJobSection, type SectionEdit } from './save-section'

export const backupJobQueryKeys = {
  all: (tenantId: string) => ['tenant', tenantId, 'backup-jobs'] as const,
  detail: (tenantId: string, id: string) => ['tenant', tenantId, 'backup-jobs', id] as const,
}
export function useBackupJobs({ includeArchived = false }: { includeArchived?: boolean } = {}) {
  const { tenantId } = useTenant()
  const whileRunning = (query: { state: { data?: BackupJob[] } }) => query.state.data?.some(job => job.lastRun && isActiveRun(job.lastRun.status)) ? 5000 : false
  return useQuery({ queryKey: includeArchived ? [...backupJobQueryKeys.all(tenantId), 'with-archived'] : backupJobQueryKeys.all(tenantId), queryFn: ({ signal }) => getBackupJobs(tenantId, signal, includeArchived), refetchInterval: whileRunning })
}
export function useRestorePoints(id: string, enabled = true) {
  const { tenantId } = useTenant()
  return useQuery({ queryKey: [...backupJobQueryKeys.detail(tenantId, id), 'restore-points'], queryFn: ({ signal }) => getRestorePoints(tenantId, id, signal), enabled: enabled && Boolean(id) })
}

export function useJobHistory(id: string, query: object) {
  const { tenantId } = useTenant()
  const visible = useVisibleTab()
  return useQuery({
    queryKey: [...backupJobQueryKeys.detail(tenantId, id), 'history', query],
    queryFn: ({ signal }) => getJobHistory(tenantId, id, query, signal),
    enabled: Boolean(id),
    placeholderData: keepPreviousData,
    refetchInterval: (state) => visible && !state.state.error && state.state.data?.items.some(row => row.isRun && isActiveRun(row.result)) ? 5000 : false,
    refetchIntervalInBackground: false,
    refetchOnWindowFocus: false,
  })
}
function useInvalidateJobs() {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return () => Promise.all(['backup-jobs', 'backup-runs', 'dashboard'].map(resource => client.invalidateQueries({ queryKey: ['tenant', tenantId, resource] })))
}
export type FullJobEdit = { input: BackupJobInput; base: JobValues; values: JobValues }
export function useSaveBackupJob(id?: string) {
  const { tenantId } = useTenant()
  const invalidate = useInvalidateJobs()
  const actions = useRef(new Map<string, { key: string; pending: number; settled: boolean }>())
  return useMutation({ mutationFn: async (input: BackupJobInput | SectionEdit | FullJobEdit) => {
    if ('section' in input) return saveJobSection(tenantId, id!, input)
    if ('input' in input) {
      const current = await getBackupJob(tenantId, id!)
      const read = (values: JobValues) => [values.name, values.agentId, values.enabled, values.configuration, values.plan, values.overlap, values.retry, values.retention]
      assertUntouched(read, initialValues(current), { section: 'source', base: input.base, values: input.values })
      return saveBackupJob(tenantId, input.input, id, undefined, current.version)
    }
    if (id) return saveBackupJob(tenantId, input, id, undefined, (await getBackupJob(tenantId, id)).version)
    const body = JSON.stringify([tenantId, input])
    const action = actions.current.get(body) ?? { key: pendingKeys.take(body), pending: 0, settled: false }
    actions.current.set(body, action)
    action.pending++
    try {
      const result = await saveBackupJob(tenantId, input, undefined, action.key)
      action.settled = true
      return result
    } catch (error) {
      if (!isUncertainError(error)) action.settled = true
      throw error
    } finally {
      if (--action.pending === 0 && action.settled) {
        actions.current.delete(body)
        pendingKeys.drop(body)
      }
    }
  }, onSuccess: invalidate, onError: invalidate })
}
export function useTrustJobCertificate() {
  const { tenantId } = useTenant()
  const invalidate = useInvalidateJobs()
  return useMutation({ mutationFn: async (id: string) => {
    const { name, agentId, configuration, retryPolicy, overlapPolicy, plan, retention, version } = await getBackupJob(tenantId, id)
    await saveBackupJob(tenantId, { name, agentId, configuration: { ...configuration, trustServerCertificate: true }, retryPolicy, overlapPolicy, plan: (plan as Plan | null) ?? null, retention }, id, undefined, version)
    return startJobRun(tenantId, id, crypto.randomUUID())
  }, retry: false, onSettled: invalidate })
}
export function useToggleBackupJob() {
  const { tenantId } = useTenant()
  const invalidate = useInvalidateJobs()
  return useMutation({ mutationFn: ({ id, enabled }: { id: string; enabled: boolean }) => {
    return setJobEnabled(tenantId, id, enabled)
  }, onSuccess: invalidate })
}
export function useRunBackupJob() {
  const { tenantId } = useTenant()
  const invalidate = useInvalidateJobs()
  const access = usePlanAccess()
  const blocked = access.status !== 'ready'
  const actions = useRef(new Map<string, { key: string; pending: boolean }>())
  const mutation = useMutation({ mutationFn: ({ id, key, backupType }: { id: string; key: string; backupType?: string }) => startJobRun(tenantId, id, key, backupType), retry: false, onSuccess: invalidate })
  const run = async (id: string, backupType?: string) => {
    if (blocked) return undefined
    const actionId = `${tenantId}/${id}/${backupType ?? 'Full'}`
    const previous = actions.current.get(actionId)
    if (previous?.pending) return undefined
    const action = previous ?? { key: crypto.randomUUID(), pending: false }
    action.pending = true
    actions.current.set(actionId, action)
    try {
      const result = await mutation.mutateAsync({ id, key: action.key, backupType })
      actions.current.delete(actionId)
      return result
    } catch (error) {
      if (error instanceof ApiError && error.status >= 400 && error.status < 500) actions.current.delete(actionId)
      throw error
    } finally { action.pending = false }
  }
  return { ...mutation, run, blocked }
}
