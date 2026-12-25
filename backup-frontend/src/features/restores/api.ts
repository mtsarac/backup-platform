import { apiRequest, tenantPath } from '@/lib/api/client'
import type { DatabaseLoginReference, RestoreFilters, RestorePage, RestorePlanPrecheckRequest, RestorePlanPrecheckView, RestorePointResolution, RestoreTargetsResponse, RestoreView, StartChainRestoreRequest, StartRestoreDiscoveryRequest, StartRestorePrecheckRequest, StartRestoreRequest, StartRestoreVerificationRequest } from './types'

export function getRestores(tenantId: string, filters: RestoreFilters = {}, signal?: AbortSignal) {
  const search = new URLSearchParams({ page: String(filters.page ?? 1), pageSize: String(filters.pageSize ?? 25) })
  if (filters.purpose) search.set('purpose', filters.purpose)
  if (filters.status) search.set('status', filters.status)
  if (filters.artifactId) search.set('artifactId', filters.artifactId)
  if (filters.agentId) search.set('agentId', filters.agentId)
  if (filters.search) search.set('search', filters.search)
  if (filters.sort) search.set('sort', filters.sort)
  if (filters.dir) search.set('dir', filters.dir)
  return apiRequest<RestorePage>(`${tenantPath(tenantId, 'restores')}?${search}`, { signal })
}
export function getRestore(tenantId: string, id: string, signal?: AbortSignal) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `restores/${encodeURIComponent(id)}`), { signal })
}
export function startRestore(tenantId: string, artifactId: string, request: StartRestoreRequest, idempotencyKey: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(artifactId)}/restore`), {
    method: 'POST', json: request, headers: { 'Idempotency-Key': idempotencyKey },
  })
}
export function startRestorePrecheck(tenantId: string, artifactId: string, request: StartRestorePrecheckRequest, idempotencyKey: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(artifactId)}/restore-precheck`), {
    method: 'POST', json: request, headers: { 'Idempotency-Key': idempotencyKey },
  })
}
export function getRestoreTargets(tenantId: string, artifactId: string, signal?: AbortSignal) {
  return apiRequest<RestoreTargetsResponse>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(artifactId)}/restore-targets`), { signal })
}
export function startRestoreDiscovery(tenantId: string, artifactId: string, request: StartRestoreDiscoveryRequest, idempotencyKey: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(artifactId)}/restore-discovery`), {
    method: 'POST', json: request, headers: { 'Idempotency-Key': idempotencyKey },
  })
}
export function cancelRestore(tenantId: string, id: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `restores/${encodeURIComponent(id)}/cancel`), { method: 'POST' })
}
export function startRestoreVerification(tenantId: string, artifactId: string, request: StartRestoreVerificationRequest, idempotencyKey: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(artifactId)}/restore-verifications`), {
    method: 'POST', json: request, headers: { 'Idempotency-Key': idempotencyKey },
  })
}
export function retryRestoreCleanup(tenantId: string, id: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `restores/${encodeURIComponent(id)}/cleanup/retry`), { method: 'POST' })
}
export function removeRollbackCopy(tenantId: string, id: string, confirmDatabaseName: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `restores/${encodeURIComponent(id)}/rollback-removal`), { method: 'POST', json: { confirmDatabaseName } })
}

export const storeDatabaseLogin = (tenantId: string, agentId: string, login: { userName: string; password: string }) =>
  apiRequest<DatabaseLoginReference>(tenantPath(tenantId, `agents/${encodeURIComponent(agentId)}/database-logins`), { method: 'POST', json: login })
export function getRestorePoints(tenantId: string, jobId: string, params: { from: string; to: string; at?: string; latest?: boolean }, signal?: AbortSignal) {
  const search = new URLSearchParams({ from: params.from, to: params.to })
  if (params.at) search.set('at', params.at)
  if (params.latest) search.set('latest', 'true')
  return apiRequest<RestorePointResolution>(tenantPath(tenantId, `backup-jobs/${encodeURIComponent(jobId)}/restore-points?${search}`), { signal })
}
export function precheckChainRestore(tenantId: string, jobId: string, request: RestorePlanPrecheckRequest) {
  return apiRequest<RestorePlanPrecheckView>(tenantPath(tenantId, `backup-jobs/${encodeURIComponent(jobId)}/restore-precheck`), { method: 'POST', json: request })
}
export function startChainRestore(tenantId: string, jobId: string, request: StartChainRestoreRequest, idempotencyKey: string) {
  return apiRequest<RestoreView>(tenantPath(tenantId, `backup-jobs/${encodeURIComponent(jobId)}/restores`), {
    method: 'POST', json: request, headers: { 'Idempotency-Key': idempotencyKey },
  })
}
