import type { components } from '@/lib/api/generated'
import type { Complete } from '@/lib/api/request-body'

type Schemas = components['schemas']

export interface PageParams {
  page?: number
  pageSize?: number
  sort?: string
  dir?: 'asc' | 'desc'
  search?: string
}

export type PagedResult<T> = Omit<Schemas['PagedResultOfPlatformTenantResponse'], 'items'> & { items: T[] }

export type AgentCounts = Schemas['AgentCountsResponse']
export type PlatformSummary = Schemas['PlatformSummaryResponse']
export type PlatformTenant = Schemas['PlatformTenantResponse']
export type TenantDeletionReplica = Schemas['TenantDeletionReplica']
export type TenantDeletionStatus = Schemas['TenantDeletionStatus']
export type TenantDeletionRetry = Schemas['TenantDeletionRetry']
export type TenantDeletionReplicaQuery = ListQueryParams & { state?: string }
export type PlatformTenantDetail = Schemas['PlatformTenantDetailResponse']
export type TenantEnrollmentResult = Schemas['EnrollmentPolicyChangeResponse']
export type PlatformMembership = Schemas['PlatformMembershipResponse']
export type AccountRole = Schemas['UserRole']
export type PlatformUser = Schemas['PlatformUserResponse']

export type SystemStatus = Schemas['SystemStatusResponse']
export type SystemStatusCertificate = Schemas['SystemStatusCertificate']
type UserBody = Complete<Schemas['PlatformUserRequest']>
export type UpdateUserInput = Pick<UserBody, 'displayName' | 'username' | 'email'> & { role: AccountRole }
export type CreateUserInput = UpdateUserInput & Pick<UserBody, 'password' | 'tenantIds'>

export type PlatformAgent = Schemas['PlatformAgentResponse']
export type PlatformAgentDetail = Schemas['PlatformAgentDetailResponse']

export interface PlatformAgentFilters extends PageParams {
  tenantId?: string
  connectivity?: string
  status?: string
}

export interface SearchParams extends PageParams {
  search?: string
  planId?: string
  unassigned?: boolean
  enrollmentEnabled?: boolean
  stoppedDeletions?: boolean
}

export interface ListQueryParams extends SearchParams {
  sort?: string
  dir?: 'asc' | 'desc'
}

export type AuditDetailValue = string | number | boolean | null

export type PlatformAuditEntry = Omit<Schemas['PlatformAuditEntryResponse'], 'details'> & { details: Record<string, AuditDetailValue> }

export interface AuditFilters extends ListQueryParams {
  tenantId?: string
}
