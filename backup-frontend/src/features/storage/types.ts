import type { ListQueryParams } from '@/features/platform/types'
import type { components } from '@/lib/api/generated'
import type { Complete } from '@/lib/api/request-body'
export type QuotaState = components['schemas']['QuotaState']
export type EntitlementStatus = components['schemas']['EntitlementStatus']
export type AccountingMode = components['schemas']['QuotaAccountingMode']

export const quotaStates: readonly QuotaState[] = ['Normal', 'Warning', 'Critical', 'OverQuota', 'Unlimited']

export type TenantQuota = components['schemas']['TenantQuotaResponse']

export type PlatformTenantQuota = components['schemas']['PlatformTenantQuotaResponse']

export type StorageUsageRow = Omit<components['schemas']['StorageUsageRowResponse'], 'state'> & { state: QuotaState | null }

export interface StorageUsageFilters extends ListQueryParams {
  quotaState?: QuotaState
  subscriptionStatus?: EntitlementStatus
  needsAttention?: boolean
}

export type StorageUsageResult = Omit<components['schemas']['StorageUsageListResponse'], 'items'> & {
  items: StorageUsageRow[]
}

export type QuotaPolicy = components['schemas']['QuotaPolicyResponse']

type QuotaPolicyBody = Complete<components['schemas']['QuotaPolicyRequest']>
export type QuotaPolicyInput = Omit<QuotaPolicyBody, 'key' | 'accountingMode'> & { accountingMode: AccountingMode }
export type CreateQuotaPolicyInput = QuotaPolicyInput & Pick<QuotaPolicyBody, 'key'>

export type QuotaPolicyUpdateResult = Omit<components['schemas']['QuotaPolicyUpdateResponse'], 'policy'> & { policy: QuotaPolicy }

export type UsageReconciliation = components['schemas']['UsageReconciliationResponse']
