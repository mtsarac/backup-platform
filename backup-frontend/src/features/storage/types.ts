import type { ListQueryParams } from '@/features/platform/types'
import type { components } from '@/lib/api/generated'
export type QuotaState = 'Normal' | 'Warning' | 'Critical' | 'OverQuota' | 'Unlimited'
export type EntitlementStatus = 'Active' | 'Suspended' | 'Expired' | 'NoSubscription'
export type AccountingMode = 'LogicalArtifactBytes' | 'PhysicalReplicaBytes'
export type EnforcementMode = 'BlockNewBackups' | 'WarnOnly' | 'None'

export const quotaStates: readonly QuotaState[] = ['Normal', 'Warning', 'Critical', 'OverQuota', 'Unlimited']

export type ScopeKind = 'all' | 'providerType' | 'ownershipType' | 'quotaScope' | 'storageConnection'
export interface ScopeSelector {
  kind: ScopeKind
  values?: string[]
}

export interface PlanSummary {
  name: string
  isSystem: boolean
  systemKey: string | null
  subscriptionEndsAt: string | null
}

export const LEGACY_UNLIMITED_KEY = 'legacy_unlimited'

interface QuotaCommon {
  limitBytes: number | null
  unlimited: boolean
  usedBytes: number
  reservedBytes: number
  remainingBytes: number | null
  state: QuotaState
  warningThreshold: number
  criticalThreshold: number
  accountingMode: AccountingMode
  enforcementMode: EnforcementMode
  subscriptionStatus: EntitlementStatus
  newBackupsAllowed: boolean
  denialCode: string | null
  plan: PlanSummary | null
  includedStorageScopes: ScopeSelector[]
  calculatedAt: string
}

export type TenantQuota = components['schemas']['TenantQuotaResponse']

export interface PlatformTenantQuota extends QuotaCommon {
  tenantId: string
  policy: { policyId: string; key: string; version: number }
}

export interface StorageUsageRow {
  tenantId: string
  tenantName: string
  plan: PlanSummary | null
  subscriptionStatus: EntitlementStatus
  limitBytes: number | null
  unlimited: boolean
  usedBytes: number | null
  reservedBytes: number | null
  remainingBytes: number | null
  state: QuotaState | null
  warningThreshold: number
  criticalThreshold: number
  accountingMode: AccountingMode
  enforcementMode: EnforcementMode
  newBackupsAllowed: boolean
  denialCode: string | null
  policy: { policyId: string; key: string; version: number }
  hasUsage: boolean
  usageCurrent: boolean
  calculatedAt: string | null
}

export interface StorageUsageFilters extends ListQueryParams {
  quotaState?: QuotaState
  subscriptionStatus?: EntitlementStatus
}

export type CentralCapacityStatus = 'Available' | 'Warning' | 'Critical' | 'CapacityUnavailable'

export interface CentralVolumeCapacity {
  configured: boolean
  status: CentralCapacityStatus
  totalBytes: number | null
  usedBytes: number | null
  freeBytes: number | null
  reservedFreeBytes: number | null
  uploadsAccepted: boolean
  reportedAt: string
}

export interface StorageUsageResult {
  items: StorageUsageRow[]
  totalCount: number
  page: number
  pageSize: number
  soldBytes?: number
  centralCapacity?: CentralVolumeCapacity
}

export interface QuotaPolicy {
  policyId: string
  key: string
  name: string
  version: number
  accountingMode: AccountingMode
  includedStorageScopes: ScopeSelector[]
  enforcementMode: EnforcementMode
  warningThresholdPercent: number
  criticalThresholdPercent: number
  enabled: boolean
  isDefault: boolean
  createdAt: string
  updatedAt: string
}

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

export interface QuotaPolicyUpdateResult {
  policy: QuotaPolicy
  tenantsRecalculated: number
}

export interface UsageReconciliation {
  tenantId: string
  drifted: boolean
  previousUsedBytes: number | null
  previousReservedBytes: number | null
  previousPolicyVersion: number | null
  usedBytes: number
  reservedBytes: number
  policyId: string
  policyVersion: number
  reservationsReleased: number
}
