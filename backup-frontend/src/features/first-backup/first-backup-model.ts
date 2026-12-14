import type { Agent } from '@/features/agents/types'
import { supportsDiscovery } from '@/features/discovery/status'

export const CAPABILITY_POLL_MS = 3000
export const awaitingCapabilities = (agents: readonly Agent[] | undefined) =>
  Boolean(agents) && !agents!.some(agent => supportsDiscovery(agent.capabilities)) && agents!.some(agent => agent.capabilities.length === 0 && !agent.capabilitiesReportedAt)
