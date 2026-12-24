import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

type DiscoveryEngine = 'mssql' | 'postgres'

export type DiscoveryAgentStatus = Schemas['DiscoveryAgentStatus']
export type DiscoveryInstanceSummary = Schemas['DiscoveryInstanceSummary']
export type DiscoveryDatabase = Schemas['DiscoveryDatabaseView']
export type DiscoveryInstanceDetail = Schemas['DiscoveryInstanceDetailResponse']
export type DiscoveryAgentList = Schemas['DiscoveryAgentListResponse']
export type DiscoveryInstanceList = Schemas['DiscoveryInstanceListResponse']

export type DiscoveryCredentialInput = Schemas['DiscoveryCredentialRequest']
export type DiscoveryInstanceFilters = { agentId?: string; engine?: DiscoveryEngine; includeMissing?: boolean }
