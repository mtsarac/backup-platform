import type { components } from '@/lib/api/generated'
import type { PageParams } from '../types'

type Schemas = components['schemas']

export type Plan = Schemas['PlanResponse']

export type EnabledFilter = 'true' | 'false'

export interface PlanFilters extends PageParams {
  enabled?: string
  search?: string
}

export interface PlanInput {
  name: string
  storageLimitBytes?: number
  unlimited?: boolean
  quotaPolicyReference?: string
}

export interface CreatePlanInput extends PlanInput {
  enabled: boolean
}

export type SubscriptionStatus = Schemas['SubscriptionStatus']

export type OverrideKind = Schemas['StorageLimitOverrideKind']
export const overrideKinds: readonly OverrideKind[] = ['none', 'limited', 'unlimited']

export interface StorageLimitOverride {
  kind: OverrideKind
  bytes?: number | null
}

export type EffectiveStorageLimit = Schemas['EffectiveStorageLimitResponse']
export type Subscription = Schemas['SubscriptionResponse']
export type TenantSubscription = Schemas['TenantSubscriptionResponse']

export interface AssignSubscriptionInput {
  planId: string
  storageLimitOverride?: StorageLimitOverride
  endsAt?: string
}

export type AssignSubscriptionResult = Omit<Schemas['AssignSubscriptionResponse'], 'outcome'> & { outcome: 'assigned' | 'changed' }
