import type { AgentCapability } from '@/features/agents/types'


export interface PageParams {
  page?: number
  pageSize?: number
  sort?: string
  dir?: 'asc' | 'desc'
  search?: string
}

export interface PagedResult<T> {
  items: T[]
  totalCount: number
  page: number
  pageSize: number
}

export interface AgentCounts {
  total: number
  online: number
  offline: number
  unknown: number
  disabled: number
  revoked: number
}

export interface PlatformSummary {
  tenants: number
  users: number
  agents: AgentCounts
  enabledBackupJobs: number
  failedRunsLast24Hours: number
}

export interface PlatformTenant {
  tenantId: string
  name: string
  memberCount: number
  agentCount: number
  enrollmentEnabled: boolean
}

export interface TenantDeletionReplica {
  replicaId: string
  artifactId: string
  provider: string
  target: string
  key: string
  status: string
  agentId: string | null
  deleteAfter: string | null
  abandonedAt: string | null
}

export interface TenantDeletionStatus {
  requestedAt: string
  pendingAgentReplicas: TenantDeletionReplica[]
}

export interface PlatformTenantDetail {
  tenantId: string
  name: string
  memberCount: number
  enabledBackupJobs: number
  agents: AgentCounts
  enrollment: { enabled: boolean; changedAt: string | null }
}

export interface TenantEnrollmentResult {
  tenantId: string
  enabled: boolean
  changed: boolean
}

export interface PlatformMembership {
  userId: string
  displayName: string
  loginIdentifier: string | null
}

export type AccountRole = 'PlatformAdmin' | 'UserAdmin'

export interface PlatformUser {
  userId: string
  displayName: string
  username: string | null
  email: string | null
  role: AccountRole
  membershipCount: number
  isDisabled?: boolean
  isManuallyDisabled?: boolean
  isSecurityDisabled?: boolean
  isNoMembershipDisabled?: boolean
  manualDisableReason?: string | null
}

export interface UpdateUserInput {
  displayName: string
  username: string
  email: string
  role: AccountRole
}

export interface CreateUserInput extends UpdateUserInput {
  password: string
  tenantIds: string[]
}

export type AgentConnectivity = 'online' | 'offline' | 'unknown'
export type AgentLifecycle = 'PendingEnrollment' | 'Active' | 'Disabled' | 'Revoked'

export interface PlatformAgent {
  tenantId: string
  tenantName: string
  agentId: string
  hostName: string | null
  status: string
  connectivity: AgentConnectivity
  operationalStatus: string
  platform: string
  osDescription: string | null
  agentVersion: string | null
  protocolVersion: string | null
  capabilityCount: number
  capabilityRevision: string | null
  capabilitiesReportedAt: string | null
  lastSeenAt: string | null
  enrolledAt: string | null
}

export interface PlatformAgentDetail extends PlatformAgent {
  lastHeartbeatAt: string | null
  lastConnectedAt: string | null
  runtimeVersion: string | null
  capabilities: AgentCapability[]
}

export interface PlatformAgentFilters extends PageParams {
  tenantId?: string
  connectivity?: string
  status?: string
}

export interface SearchParams extends PageParams {
  search?: string
}

/** What a server-paged list endpoint accepts besides its own filters (the wire contract of `toServerQuery`). */
export interface ListQueryParams extends SearchParams {
  sort?: string
  dir?: 'asc' | 'desc'
}

export type AuditDetailValue = string | number | boolean | null

export interface PlatformAuditEntry {
  id: string
  at: string
  actorUserId: string
  actorDisplayName: string | null
  actorKind: 'PlatformAdmin' | 'UserAdmin' | 'System' | 'User' | 'Anonymous'
  action: string
  tenantId: string | null
  tenantName: string | null
  targetType: string
  targetId: string
  details: Record<string, AuditDetailValue>
}

export interface AuditFilters extends ListQueryParams {
  tenantId?: string
}
