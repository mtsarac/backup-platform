import { apiRequest } from '@/lib/api/client'

export type FeatureKey = 'sms' | 'smb' | 'sizeAnomaly' | 'windowsVss' | 'linuxSnapshots' | 'externalSecrets' | 'replicaRepair'

let flags: Partial<Record<FeatureKey, boolean>> = {}

export async function loadFeatureFlags() {
  flags = await apiRequest<typeof flags>('features').catch(() => ({}))
}

export const isFeatureEnabled = (key: FeatureKey) => flags[key] === true

export const setFeatureFlags = (next: typeof flags) => { flags = next }
