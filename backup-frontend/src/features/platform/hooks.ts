import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  addMembership, assignTemporaryPassword, completeTenantDeletion, createTenant, createUser, disableUser, forceFinishTenantDeletion, retryTenantDeletionReplica, retryStoppedTenantDeletion, getTenantDeletionReplicas, getAudit, getMemberships, getPlatformAgent, getPlatformEncryptionStatus,
  getPlatformAgents, getSummary, getSystemStatus, getTenant, getTenantDeletion, getTenantMemberCandidates, getTenantMembers, getTenants, getUsers, removeMembership, removeTenantMember, renameTenant, requestTenantDeletion, setTenantEnrollment, updateUser, addTenantMember,
} from './api'
import type { PlanFilters } from './plans/types'
import type { StorageUsageFilters } from '@/features/storage/types'
import type { AuditFilters, CreateUserInput, ListQueryParams, PageParams, PlatformAgentFilters, SearchParams, TenantDeletionReplicaQuery, UpdateUserInput } from './types'

export const platformKeys = {
  all: ['platform'] as const,
  summary: ['platform', 'summary'] as const,
  encryptionStatus: ['platform', 'encryption-status'] as const,
  systemStatus: ['platform', 'system-status'] as const,
  tenants: ['platform', 'tenants'] as const,
  tenantList: (params: SearchParams) => ['platform', 'tenants', 'list', params] as const,
  tenant: (tenantId: string) => ['platform', 'tenants', 'detail', tenantId] as const,
  tenantDeletion: (tenantId: string) => ['platform', 'tenants', 'deletion', tenantId] as const,
  tenantDeletionReplicas: (tenantId: string, params: TenantDeletionReplicaQuery) => ['platform', 'tenants', 'deletion', tenantId, 'replicas', params] as const,
  membershipPage: (tenantId: string, params: PageParams) => ['platform', 'tenants', 'memberships', tenantId, params] as const,
  tenantMembershipPage: (tenantId: string, params: PageParams) => ['tenant', tenantId, 'members', params] as const,
  tenantMemberCandidates: (tenantId: string, params: SearchParams) => ['tenant', tenantId, 'member-candidates', params] as const,
  users: ['platform', 'users'] as const,
  userList: (params: SearchParams) => ['platform', 'users', 'list', params] as const,
  agents: ['platform', 'agents'] as const,
  agentList: (filters: PlatformAgentFilters) => ['platform', 'agents', 'list', filters] as const,
  agent: (tenantId: string, agentId: string) => ['platform', 'agents', 'detail', tenantId, agentId] as const,
  plans: ['platform', 'plans'] as const,
  planList: (filters: PlanFilters) => ['platform', 'plans', 'list', filters] as const,
  subscription: (tenantId: string) => ['platform', 'tenants', 'subscription', tenantId] as const,
  subscriptionHistory: (tenantId: string) => ['platform', 'tenants', 'subscriptions', tenantId] as const,
  subscriptionHistoryPage: (tenantId: string, params: ListQueryParams) => ['platform', 'tenants', 'subscriptions', tenantId, params] as const,
  storage: ['platform', 'storage'] as const,
  storageUsageList: (filters: StorageUsageFilters) => ['platform', 'storage', 'usage', filters] as const,
  tenantQuota: (tenantId: string) => ['platform', 'storage', 'tenant', tenantId] as const,
  quotaPolicies: ['platform', 'storage', 'policies'] as const,
  storageAreas: ['platform', 'storage', 'areas'] as const,
  mountedStorageFolders: ['platform', 'storage', 'mounted-folders'] as const,
  areaWorkspaces: (areaId: string) => ['platform', 'storage', 'areas', areaId, 'workspaces'] as const,
  workspaceMove: (moveId: string) => ['platform', 'storage', 'moves', moveId] as const,
  audit: ['platform', 'audit'] as const,
  auditList: (filters: AuditFilters) => ['platform', 'audit', 'list', filters] as const,
}

export function usePlatformSummary() {
  return useQuery({ queryKey: platformKeys.summary, queryFn: ({ signal }) => getSummary(signal) })
}

export function usePlatformEncryptionStatus() {
  return useQuery({ queryKey: platformKeys.encryptionStatus, queryFn: ({ signal }) => getPlatformEncryptionStatus(signal) })
}

export function useSystemStatus() {
  return useQuery({ queryKey: platformKeys.systemStatus, queryFn: ({ signal }) => getSystemStatus(signal) })
}

export function usePlatformTenants(params: SearchParams) {
  return useQuery({ queryKey: platformKeys.tenantList(params), queryFn: ({ signal }) => getTenants(params, signal), placeholderData: keepPreviousData })
}

export function usePlatformTenant(tenantId: string) {
  return useQuery({ queryKey: platformKeys.tenant(tenantId), queryFn: ({ signal }) => getTenant(tenantId, signal), enabled: Boolean(tenantId) })
}

export function useTenantDeletion(tenantId: string) {
  return useQuery({ queryKey: platformKeys.tenantDeletion(tenantId), queryFn: ({ signal }) => getTenantDeletion(tenantId, signal), enabled: Boolean(tenantId), retry: false })
}

function useDeletionMutation(run: (input: string) => Promise<unknown>) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: run,
    onSettled: () => {
      void client.invalidateQueries({ queryKey: platformKeys.tenants })
      void client.invalidateQueries({ queryKey: platformKeys.systemStatus });
      void client.invalidateQueries({ queryKey: platformKeys.audit })
    },
  })
}

export function useTenantDeletionReplicas(tenantId: string, params: TenantDeletionReplicaQuery) {
  return useQuery({ queryKey: platformKeys.tenantDeletionReplicas(tenantId, params), queryFn: ({ signal }) => getTenantDeletionReplicas(tenantId, params, signal), placeholderData: keepPreviousData })
}

export const useRetryStoppedTenantDeletion = (tenantId: string) => useDeletionMutation(() => retryStoppedTenantDeletion(tenantId))
export const useRequestTenantDeletion = (tenantId: string) => useDeletionMutation((name) => requestTenantDeletion(tenantId, name))
export const useCompleteTenantDeletion = (tenantId: string) => useDeletionMutation((name) => completeTenantDeletion(tenantId, name))
export const useRetryTenantDeletionReplica = (tenantId: string) => useDeletionMutation((replicaId) => retryTenantDeletionReplica(tenantId, replicaId))
export const useForceFinishTenantDeletion = (tenantId: string) => useDeletionMutation((name) => forceFinishTenantDeletion(tenantId, name))

export function usePlatformMemberships(tenantId: string, params: PageParams) {
  return useQuery({ queryKey: platformKeys.membershipPage(tenantId, params), queryFn: ({ signal }) => getMemberships(tenantId, params, signal), enabled: Boolean(tenantId), placeholderData: keepPreviousData })
}

export function usePlatformUsers(params: SearchParams, enabled = true) {
  return useQuery({ queryKey: platformKeys.userList(params), queryFn: ({ signal }) => getUsers(params, signal), enabled, placeholderData: keepPreviousData })
}

export function usePlatformAgents(filters: PlatformAgentFilters) {
  return useQuery({ queryKey: platformKeys.agentList(filters), queryFn: ({ signal }) => getPlatformAgents(filters, signal), placeholderData: keepPreviousData })
}

export function usePlatformAgent(tenantId: string, agentId: string) {
  return useQuery({ queryKey: platformKeys.agent(tenantId, agentId), queryFn: ({ signal }) => getPlatformAgent(tenantId, agentId, signal), enabled: Boolean(tenantId && agentId) })
}

export function usePlatformAudit(filters: AuditFilters) {
  return useQuery({ queryKey: platformKeys.auditList(filters), queryFn: ({ signal }) => getAudit(filters, signal), placeholderData: keepPreviousData })
}

export function useCreateTenant() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (name: string) => createTenant(name),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.tenants }),
      client.invalidateQueries({ queryKey: platformKeys.summary }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}

export function useRenameTenant(tenantId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (name: string) => renameTenant(tenantId, name),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.tenants }),
      client.invalidateQueries({ queryKey: platformKeys.agents }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}

export function useSetTenantEnrollment(tenantId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (enabled: boolean) => setTenantEnrollment(tenantId, enabled),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.tenants }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}

function invalidateMembershipViews(client: ReturnType<typeof useQueryClient>) {
  return Promise.all([
    client.invalidateQueries({ queryKey: platformKeys.tenants }),
    client.invalidateQueries({ queryKey: platformKeys.users }),
    client.invalidateQueries({ queryKey: platformKeys.audit }),
  ])
}

export function useAddMembership(tenantId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (userId: string) => addMembership(tenantId, userId),
    onSuccess: () => invalidateMembershipViews(client),
  })
}


export function useRemoveMembership(tenantId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (userId: string) => removeMembership(tenantId, userId),
    onSuccess: () => invalidateMembershipViews(client),
  })
}

export function useTenantMemberships(tenantId: string, params: PageParams) {
  return useQuery({ queryKey: platformKeys.tenantMembershipPage(tenantId, params), queryFn: ({ signal }) => getTenantMembers(tenantId, params, signal), enabled: Boolean(tenantId), placeholderData: keepPreviousData })
}

export function useTenantMemberCandidates(tenantId: string, params: SearchParams) {
  return useQuery({ queryKey: platformKeys.tenantMemberCandidates(tenantId, params), queryFn: ({ signal }) => getTenantMemberCandidates(tenantId, params, signal), enabled: Boolean(tenantId), placeholderData: keepPreviousData })
}

export function useAddTenantMember(tenantId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (userId: string) => addTenantMember(tenantId, userId),
    onSuccess: () => client.invalidateQueries({ queryKey: ['tenant', tenantId, 'members'] }),
  })
}

export function useRemoveTenantMember(tenantId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (userId: string) => removeTenantMember(tenantId, userId),
    onSuccess: () => client.invalidateQueries({ queryKey: ['tenant', tenantId, 'members'] }),
  })
}

export function useCreateUser() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: CreateUserInput) => createUser(input),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.users }),
      client.invalidateQueries({ queryKey: platformKeys.tenants }),
      client.invalidateQueries({ queryKey: platformKeys.summary }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}

export function useUpdateUser(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: UpdateUserInput) => updateUser(id, input),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.users }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}

export function useDisableUser(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (reason?: string) => disableUser(id, reason),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.users }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}

export function useAssignTemporaryPassword(id: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (temporaryPassword: string) => assignTemporaryPassword(id, temporaryPassword),
    onSuccess: () => Promise.all([
      client.invalidateQueries({ queryKey: platformKeys.users }),
      client.invalidateQueries({ queryKey: platformKeys.audit }),
    ]),
  })
}
