import type { components } from '@/lib/api/generated'
import type { Complete } from '@/lib/api/request-body'
import type { PageParams } from '../types'

type Schemas = components['schemas']

export type Plan = Schemas['PlanResponse']

export type EnabledFilter = 'true' | 'false'

export interface PlanFilters extends PageParams {
  enabled?: string
  search?: string
}

type PlanBody = Complete<Schemas['PlanRequest']>
export type PlanInput = Pick<PlanBody, 'name'> & Partial<Pick<PlanBody, 'storageLimitBytes' | 'unlimited' | 'quotaPolicyReference'>>
export type CreatePlanInput = PlanInput & Pick<PlanBody, 'enabled'>

export type SubscriptionStatus = Schemas['SubscriptionStatus']

export type OverrideKind = Schemas['StorageLimitOverrideKind']
export const overrideKinds: readonly OverrideKind[] = ['none', 'limited', 'unlimited']

export type StorageLimitOverride = Omit<Schemas['StorageLimitOverrideRequest'], 'kind'> & { kind: OverrideKind }

export type EffectiveStorageLimit = Schemas['EffectiveStorageLimitResponse']
export type Subscription = Schemas['SubscriptionResponse']
export type TenantSubscription = Schemas['TenantSubscriptionResponse']

type AssignBody = Complete<Schemas['AssignPlanRequest']>
export type AssignSubscriptionInput = Pick<AssignBody, 'planId'> & Partial<Pick<AssignBody, 'endsAt'>> & { storageLimitOverride?: StorageLimitOverride }

export type AssignSubscriptionResult = Omit<Schemas['AssignSubscriptionResponse'], 'outcome'> & { outcome: 'assigned' | 'changed' }
