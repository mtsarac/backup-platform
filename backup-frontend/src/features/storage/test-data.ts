import type { TenantQuota } from './types'

export const assignedPlan = { name: 'Standart', isSystem: false, systemKey: null, subscriptionEndsAt: null } as const

export function makeTenantQuota(patch: Partial<TenantQuota> = {}): TenantQuota {
  return {
    limitBytes: 10_000_000_000, unlimited: false, usedBytes: 1_000_000_000, reservedBytes: 0, remainingBytes: 9_000_000_000,
    state: 'Normal', warningThreshold: 80, criticalThreshold: 90, accountingMode: 'LogicalArtifactBytes',
    subscriptionStatus: 'Active', newBackupsAllowed: true, denialCode: null, enforcementMode: 'BlockNewBackups',
    plan: assignedPlan, includedStorageScopes: [], calculatedAt: '2026-12-18T00:00:00Z', ...patch,
  } as TenantQuota
}

export const noPlanQuota = () => makeTenantQuota({ plan: null, subscriptionStatus: 'NoSubscription', limitBytes: null, unlimited: true, remainingBytes: null, state: 'Unlimited' })
