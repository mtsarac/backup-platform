import { apiRequest } from '@/lib/api/client'
import { query } from '../api'
import type { components } from '@/lib/api/generated'
import type {
  CreateQuotaPolicyInput, PlatformTenantQuota, QuotaPolicy, QuotaPolicyInput, QuotaPolicyUpdateResult, StorageUsageFilters,
  StorageUsageResult, UsageReconciliation,
} from '@/features/storage/types'

const tenantUrl = (tenantId: string) => `platform/tenants/${encodeURIComponent(tenantId)}`

export function getStorageUsage(filters: StorageUsageFilters, signal?: AbortSignal) {
  return apiRequest<StorageUsageResult>(`platform/storage-usage${query(filters)}`, { signal })
}

export function getPlatformTenantQuota(tenantId: string, signal?: AbortSignal) {
  return apiRequest<PlatformTenantQuota>(`${tenantUrl(tenantId)}/quota`, { signal })
}

export function reconcileUsage(tenantId: string) {
  return apiRequest<UsageReconciliation>(`${tenantUrl(tenantId)}/storage-usage/reconcile`, { method: 'POST' })
}

export function rebuildUsage(tenantId: string) {
  return apiRequest<UsageReconciliation>(`${tenantUrl(tenantId)}/storage-usage/rebuild`, { method: 'POST' })
}

export function getQuotaPolicies(signal?: AbortSignal) {
  return apiRequest<Omit<components['schemas']['QuotaPolicyListResponse'], 'items'> & { items: QuotaPolicy[] }>('platform/quota-policies', { signal })
}

export function createQuotaPolicy(input: CreateQuotaPolicyInput) {
  return apiRequest<QuotaPolicy>('platform/quota-policies', { method: 'POST', json: input })
}

export function updateQuotaPolicy(policyId: string, input: QuotaPolicyInput) {
  return apiRequest<QuotaPolicyUpdateResult>(`platform/quota-policies/${encodeURIComponent(policyId)}`, { method: 'PUT', json: input })
}
