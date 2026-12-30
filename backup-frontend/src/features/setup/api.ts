import { apiRequest } from '@/lib/api/client'
import type { components } from '@/lib/api/generated'

export type SetupStart = components['schemas']['SetupStartResponse']
export interface SetupFinishInput {
  attemptId: string; displayName: string; loginIdentifier: string; email: string; password: string; confirmed: boolean
}
export const setupStatusKey = ['setup', 'status'] as const
export const getSetupStatus = (signal?: AbortSignal) => apiRequest<components['schemas']['SetupStatusResponse']>('setup/status', { signal })
export const startPlatformSetup = () => apiRequest<SetupStart>('setup/start', { method: 'POST' })
export const finishPlatformSetup = (json: SetupFinishInput) => apiRequest<void>('setup/finish', { method: 'POST', json })
