import type { ListQueryParams } from '@/features/platform/types'
import type { components } from '@/lib/api/generated'
export type QuotaState = components['schemas']['QuotaState']
export type EntitlementStatus = components['schemas']['EntitlementStatus']
export type AccountingMode = components['schemas']['QuotaAccountingMode']
export type EnforcementMode = components['schemas']['QuotaEnforcementMode']

export const quotaStates: readonly QuotaState[] = ['Normal', 'Warning', 'Critical', 'OverQuota', 'Unlimited']

export type ScopeKind = 'all' | 'providerType' | 'ownershipType' | 'quotaScope' | 'storageConnection'
export type ScopeSelector = Omit<components['schemas']['QuotaScopeSelectorResponse'], 'kind' | 'values'> & { kind: ScopeKind; values?: string[] }

export type PlanSummary = components['schemas']['QuotaPlanResponse']

export const LEGACY_UNLIMITED_KEY = 'legacy_unlimited'

export type TenantQuota = components['schemas']['TenantQuotaResponse']

export type PlatformTenantQuota = Omit<components['schemas']['PlatformTenantQuotaResponse'], 'includedStorageScopes'> & { includedStorageScopes: ScopeSelector[] }

export type StorageUsageRow = Omit<components['schemas']['StorageUsageRowResponse'], 'state'> & { state: QuotaState | null }

export interface StorageUsageFilters extends ListQueryParams {
  quotaState?: QuotaState
  subscriptionStatus?: EntitlementStatus
}

export type CentralCapacityStatus = 'Available' | 'Warning' | 'Critical' | 'CapacityUnavailable'

export type CentralVolumeCapacity = Omit<components['schemas']['CentralVolumeCapacity'], 'status'> & { status: CentralCapacityStatus }

export type StorageUsageResult = Omit<components['schemas']['StorageUsageListResponse'], 'items' | 'centralCapacity'> & {
  items: StorageUsageRow[]
  centralCapacity: CentralVolumeCapacity
}

export type QuotaPolicy = Omit<components['schemas']['QuotaPolicyResponse'], 'includedStorageScopes'> & { includedStorageScopes: ScopeSelector[] }

export interface QuotaPolicyInput {
  name: string
  accountingMode: AccountingMode
  includedStorageScopes: ScopeSelector[]
  enforcementMode: EnforcementMode
  warningThresholdPercent: number
  criticalThresholdPercent: number
  enabled: boolean
}

export interface CreateQuotaPolicyInput extends QuotaPolicyInput {
  key: string
}

export type QuotaPolicyUpdateResult = Omit<components['schemas']['QuotaPolicyUpdateResponse'], 'policy'> & { policy: QuotaPolicy }

export type UsageReconciliation = components['schemas']['UsageReconciliationResponse']
