import { apiRequest } from '@/lib/api/client'
import type { components } from '@/lib/api/generated'

export type AgentSettings = components['schemas']['AgentSettingsResponse']

export interface AgentSettingsInput { serverUrl: string | null; enrollmentTokenLifetimeMinutes: number }

const path = 'platform/agent-settings'

export function getAgentSettings(signal?: AbortSignal) {
  return apiRequest<AgentSettings>(path, { signal })
}

export function updateAgentSettings(input: AgentSettingsInput) {
  return apiRequest<AgentSettings>(path, { method: 'PUT', json: input })
}
