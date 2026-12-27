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

export type StorageArea = components['schemas']['StorageAreaView']
export type MountedStorageFolder = components['schemas']['StorageAreaMountedFolderView']
export type StorageAreaWorkspace = components['schemas']['StorageAreaWorkspaceView']
export type WorkspaceMove = components['schemas']['WorkspaceMoveView']

export interface WorkspaceMoveRequest {
  workspaceId: string
  targetAreaId: string
  maintenanceConfirmed: boolean
}

export function getStorageAreas(signal?: AbortSignal) {
  return apiRequest<components['schemas']['StorageAreaListResponse']>('platform/storage/areas', { signal })
}

export function getMountedStorageFolders(signal?: AbortSignal) {
  return apiRequest<components['schemas']['StorageAreaMountedFolderListResponse']>('platform/storage/areas/mounted-folders', { signal })
}

export function createStorageArea(input: components['schemas']['StorageAreaRequest']) {
  return apiRequest<components['schemas']['StorageAreaView']>('platform/storage/areas', { method: 'POST', json: input })
}

export function updateStorageArea(areaId: string, input: components['schemas']['StorageAreaRequest']) {
  return apiRequest<components['schemas']['StorageAreaView']>(`platform/storage/areas/${encodeURIComponent(areaId)}`, { method: 'PUT', json: input })
}

export function deleteStorageArea(areaId: string) {
  return apiRequest<void>(`platform/storage/areas/${encodeURIComponent(areaId)}`, { method: 'DELETE' })
}

export function getAreaWorkspaces(areaId: string, signal?: AbortSignal) {
  return apiRequest<components['schemas']['StorageAreaWorkspaceListResponse']>(`platform/storage/areas/${encodeURIComponent(areaId)}/workspaces`, { signal })
}

export function requestWorkspaceMove(input: WorkspaceMoveRequest) {
  return apiRequest<components['schemas']['WorkspaceMoveRequestResponse']>('platform/storage/moves', { method: 'POST', json: input })
}

export function getWorkspaceMove(moveId: string, signal?: AbortSignal) {
  return apiRequest<WorkspaceMove>(`platform/storage/moves/${encodeURIComponent(moveId)}`, { signal })
}

export function retryWorkspaceMoveCleanup(moveId: string) {
  return apiRequest<components['schemas']['WorkspaceMoveRetryResponse']>(`platform/storage/moves/${encodeURIComponent(moveId)}/retry-cleanup`, { method: 'POST' })
}
