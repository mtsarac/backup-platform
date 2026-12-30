import { apiRequest } from '@/lib/api/client'
import type { components } from '@/lib/api/generated'
import type {
  AuditFilters, CreateUserInput, ListQueryParams, PageParams, PagedResult, PlatformAgent, PlatformAgentDetail,
  PlatformAgentFilters, PlatformAuditEntry, PlatformMembership, PlatformSummary, PlatformTenant, PlatformTenantDetail,
  PlatformUser, SearchParams, SystemStatus, TenantDeletionReplica, TenantDeletionReplicaQuery, TenantDeletionRetry, TenantDeletionStatus, TenantEnrollmentResult, UpdateUserInput,
} from './types'
import type {
  AssignSubscriptionInput, AssignSubscriptionResult, CreatePlanInput, Plan, PlanFilters, PlanInput, StorageLimitOverride,
  Subscription, TenantSubscription,
} from './plans/types'

export function query(params: object) {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') search.set(key, String(value))
  }
  const text = search.toString()
  return text ? `?${text}` : ''
}

type PlatformEncryptionStatus = components['schemas']['PlatformEncryptionStatusResponse']
export type RecoveryFileHandover = components['schemas']['RecoveryFileResponse']

const tenantUrl = (tenantId: string) => `platform/tenants/${encodeURIComponent(tenantId)}`

export function getSummary(signal?: AbortSignal) {
  return apiRequest<PlatformSummary>('platform/summary', { signal })
}

export function getPlatformEncryptionStatus(signal?: AbortSignal) {
  return apiRequest<PlatformEncryptionStatus>('platform/encryption/status', { signal })
}

export function issueRecoveryFile(currentPassword: string) {
  return apiRequest<RecoveryFileHandover>('platform/encryption/recovery-file', { method: 'POST', json: { currentPassword } })
}

export function getSystemStatus(signal?: AbortSignal) {
  return apiRequest<SystemStatus>('platform/system-status', { signal })
}

export function getTenants(params: SearchParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformTenant>>(`platform/tenants${query(params)}`, { signal })
}

export function createTenant(name: string) {
  return apiRequest<PlatformTenant>('platform/tenants', { method: 'POST', json: { name } })
}

export function getTenant(tenantId: string, signal?: AbortSignal) {
  return apiRequest<PlatformTenantDetail>(tenantUrl(tenantId), { signal })
}

export function renameTenant(tenantId: string, name: string) {
  return apiRequest<PlatformTenant>(tenantUrl(tenantId), { method: 'PUT', json: { name } })
}

export function getTenantDeletion(tenantId: string, signal?: AbortSignal) {
  return apiRequest<TenantDeletionStatus | undefined>(`${tenantUrl(tenantId)}/deletion`, { signal }).then(status => status ?? null)
}

export function requestTenantDeletion(tenantId: string, confirmation: string) {
  return apiRequest<unknown>(`${tenantUrl(tenantId)}/deletion`, { method: 'POST', json: { confirmation } })
}

export function completeTenantDeletion(tenantId: string, confirmation: string) {
  return apiRequest<unknown>(`${tenantUrl(tenantId)}/deletion/complete`, { method: 'POST', json: { confirmation } })
}

export function getTenantDeletionReplicas(tenantId: string, params: TenantDeletionReplicaQuery, signal?: AbortSignal) {
  return apiRequest<PagedResult<TenantDeletionReplica>>(`${tenantUrl(tenantId)}/deletion/replicas${query(params)}`, { signal })
}

export function retryStoppedTenantDeletion(tenantId: string) {
  return apiRequest<TenantDeletionRetry>(`${tenantUrl(tenantId)}/deletion/retry-stopped`, { method: 'POST' })
}

export function retryTenantDeletionReplica(tenantId: string, replicaId: string) {
  return apiRequest<unknown>(`${tenantUrl(tenantId)}/deletion/replicas/${encodeURIComponent(replicaId)}/retry-delete`, { method: 'POST' })
}

export function forceFinishTenantDeletion(tenantId: string, confirmation: string) {
  return apiRequest<unknown>(`${tenantUrl(tenantId)}/deletion/force-finish`, { method: 'POST', json: { confirmation } })
}

export function setTenantEnrollment(tenantId: string, enabled: boolean) {
  return apiRequest<TenantEnrollmentResult>(`${tenantUrl(tenantId)}/agent-enrollment`, { method: 'PUT', json: { enabled } })
}

export function getMemberships(tenantId: string, params: PageParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformMembership>>(`${tenantUrl(tenantId)}/memberships${query(params)}`, { signal })
}

export function addMembership(tenantId: string, userId: string) {
  return apiRequest<PlatformMembership>(`${tenantUrl(tenantId)}/memberships`, { method: 'POST', json: { userId } })
}


export function removeMembership(tenantId: string, userId: string) {
  return apiRequest<void>(`${tenantUrl(tenantId)}/memberships/${encodeURIComponent(userId)}`, { method: 'DELETE' })
}

const tenantMembersUrl = (tenantId: string) => `tenants/${encodeURIComponent(tenantId)}/members`

export function getTenantMembers(tenantId: string, params: PageParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformMembership>>(`${tenantMembersUrl(tenantId)}${query(params)}`, { signal })
}

export function getTenantMemberCandidates(tenantId: string, params: SearchParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformUser>>(`${tenantMembersUrl(tenantId)}/candidates${query(params)}`, { signal })
}

export function addTenantMember(tenantId: string, userId: string) {
  return apiRequest<PlatformMembership>(tenantMembersUrl(tenantId), { method: 'POST', json: { userId } })
}

export function removeTenantMember(tenantId: string, userId: string) {
  return apiRequest<void>(`${tenantMembersUrl(tenantId)}/${encodeURIComponent(userId)}`, { method: 'DELETE' })
}

export function getUsers(params: SearchParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformUser>>(`platform/users${query(params)}`, { signal })
}

export function createUser(input: CreateUserInput) {
  return apiRequest<PlatformUser>('platform/users', { method: 'POST', json: input })
}

export function updateUser(id: string, input: UpdateUserInput) {
  return apiRequest<PlatformUser>(`platform/users/${encodeURIComponent(id)}`, { method: 'PUT', json: input })
}

export function disableUser(id: string, reason?: string) {
  return apiRequest<PlatformUser>(`platform/users/${encodeURIComponent(id)}/disable`, { method: 'POST', json: { reason } })
}

export function enableUser(id: string) {
  return apiRequest<PlatformUser>(`platform/users/${encodeURIComponent(id)}/enable`, { method: 'POST' })
}

export function cancelUserDeletion(id: string) {
  return apiRequest<void>(`platform/users/${encodeURIComponent(id)}/deletion/cancel`, { method: 'POST' })
}

export function assignTemporaryPassword(userId: string, temporaryPassword: string) {
  return apiRequest<PlatformUser>(`platform/users/${encodeURIComponent(userId)}/temporary-password`, { method: 'POST', json: { temporaryPassword } })
}

export function getPlatformAgents(filters: PlatformAgentFilters, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformAgent>>(`platform/agents${query(filters)}`, { signal })
}

export function getPlatformAgent(tenantId: string, agentId: string, signal?: AbortSignal) {
  return apiRequest<PlatformAgentDetail>(`${tenantUrl(tenantId)}/agents/${encodeURIComponent(agentId)}`, { signal })
}

export function getAudit(filters: AuditFilters, signal?: AbortSignal) {
  return apiRequest<PagedResult<PlatformAuditEntry>>(`platform/audit${query(filters)}`, { signal })
}

const planUrl = (planId: string) => `platform/plans/${encodeURIComponent(planId)}`
const subscriptionUrl = (tenantId: string) => `${tenantUrl(tenantId)}/subscription`

export function getPlans(filters: PlanFilters, signal?: AbortSignal) {
  return apiRequest<PagedResult<Plan>>(`platform/plans${query(filters)}`, { signal })
}

export function createPlan(input: CreatePlanInput) {
  return apiRequest<Plan>('platform/plans', { method: 'POST', json: input })
}

export function updatePlan(planId: string, input: PlanInput) {
  return apiRequest<Plan>(planUrl(planId), { method: 'PUT', json: input })
}

export function setPlanEnabled(planId: string, enabled: boolean) {
  return apiRequest<Plan>(`${planUrl(planId)}/enabled`, { method: 'PUT', json: { enabled } })
}

export function getTenantSubscription(tenantId: string, signal?: AbortSignal) {
  return apiRequest<TenantSubscription>(subscriptionUrl(tenantId), { signal })
}

export function getSubscriptionHistory(tenantId: string, params: ListQueryParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<Subscription>>(`${tenantUrl(tenantId)}/subscriptions${query(params)}`, { signal })
}

export function assignSubscriptionPlan(tenantId: string, input: AssignSubscriptionInput) {
  return apiRequest<AssignSubscriptionResult>(subscriptionUrl(tenantId), { method: 'PUT', json: input })
}

export function suspendSubscription(tenantId: string) {
  return apiRequest<Subscription>(`${subscriptionUrl(tenantId)}/suspend`, { method: 'POST' })
}

export function removeSubscription(tenantId: string) {
  return apiRequest<Subscription>(subscriptionUrl(tenantId), { method: 'DELETE' })
}

export function resumeSubscription(tenantId: string) {
  return apiRequest<Subscription>(`${subscriptionUrl(tenantId)}/resume`, { method: 'POST' })
}

export function setStorageLimitOverride(tenantId: string, override: StorageLimitOverride) {
  return apiRequest<Subscription>(`${subscriptionUrl(tenantId)}/storage-limit-override`, { method: 'PUT', json: override })
}
