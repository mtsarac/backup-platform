import { keepPreviousData, useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query'
import { STORAGE_POLL_MS } from '@/features/storage/hooks'
import type { CreateQuotaPolicyInput, QuotaPolicyInput, StorageUsageFilters } from '@/features/storage/types'
import { useVisibleTab } from '@/hooks/use-visible-tab'
import { platformKeys } from '../hooks'
import {
  createQuotaPolicy, createStorageArea, deleteStorageArea, getAreaWorkspaces, getMountedStorageFolders, getPlatformTenantQuota, getQuotaPolicies, getStorageAreas, getStorageUsage, getWorkspaceMove,
  rebuildUsage, reconcileUsage, requestWorkspaceMove, retryWorkspaceMoveCleanup, updateQuotaPolicy, updateStorageArea,
} from './api'
import type { components } from '@/lib/api/generated'

const USAGE_LIST_POLL_MS = 30_000
const MOVE_POLL_MS = 2_000

type Client = ReturnType<typeof useQueryClient>

function tenantQuotaPredicate(tenantId?: string) {
  return (query: { queryKey: readonly unknown[] }) => query.queryKey[0] === 'tenant' && query.queryKey[2] === 'storage-quota' && (tenantId === undefined || query.queryKey[1] === tenantId)
}

export function invalidateStorageViews(client: Client, tenantId?: string) {
  return Promise.all([
    client.invalidateQueries({ queryKey: platformKeys.storage }),
    client.invalidateQueries({ predicate: tenantQuotaPredicate(tenantId) }),
  ])
}

export function useStorageUsage(filters: StorageUsageFilters) {
  const visible = useVisibleTab()
  return useQuery({
    queryKey: platformKeys.storageUsageList(filters),
    queryFn: ({ signal }) => getStorageUsage(filters, signal),
    placeholderData: keepPreviousData,
    staleTime: 0,
    refetchOnMount: 'always',
    refetchInterval: (query) => visible && !query.state.error ? USAGE_LIST_POLL_MS : false,
    refetchIntervalInBackground: false,
  })
}

export function usePlatformTenantQuota(tenantId: string) {
  const visible = useVisibleTab()
  return useQuery({
    queryKey: platformKeys.tenantQuota(tenantId),
    queryFn: ({ signal }) => getPlatformTenantQuota(tenantId, signal),
    enabled: Boolean(tenantId),
    staleTime: 0,
    refetchOnMount: 'always',
    refetchInterval: (query) => visible && !query.state.error ? STORAGE_POLL_MS : false,
    refetchIntervalInBackground: false,
  })
}

export function useQuotaPolicies() {
  return useQuery({ queryKey: platformKeys.quotaPolicies, queryFn: ({ signal }) => getQuotaPolicies(signal), staleTime: 0, refetchOnMount: 'always' })
}

function useUsageOperation(tenantId: string, run: (tenantId: string) => ReturnType<typeof reconcileUsage>) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => run(tenantId),
    onSettled: () => Promise.all([invalidateStorageViews(client, tenantId), client.invalidateQueries({ queryKey: platformKeys.audit })]),
  })
}

export function useReconcileUsage(tenantId: string) {
  return useUsageOperation(tenantId, reconcileUsage)
}

export function useRebuildUsage(tenantId: string) {
  return useUsageOperation(tenantId, rebuildUsage)
}

function refreshAfterPolicyChange(client: Client) {
  return Promise.all([
    invalidateStorageViews(client),
    client.invalidateQueries({ queryKey: platformKeys.plans }),
    client.invalidateQueries({ queryKey: platformKeys.audit }),
  ])
}

export function useCreateQuotaPolicy() {
  const client = useQueryClient()
  return useMutation({ mutationFn: (input: CreateQuotaPolicyInput) => createQuotaPolicy(input), onSettled: () => refreshAfterPolicyChange(client) })
}

export function useUpdateQuotaPolicy(policyId: string) {
  const client = useQueryClient()
  return useMutation({ mutationFn: (input: QuotaPolicyInput) => updateQuotaPolicy(policyId, input), onSettled: () => refreshAfterPolicyChange(client) })
}

export function useStorageAreas() {
  return useQuery({ queryKey: platformKeys.storageAreas, queryFn: ({ signal }) => getStorageAreas(signal), staleTime: 0, refetchOnMount: 'always' })
}

export function useMountedStorageFolders(enabled = true) {
  return useQuery({ queryKey: platformKeys.mountedStorageFolders, queryFn: ({ signal }) => getMountedStorageFolders(signal), enabled, staleTime: 0, refetchOnMount: 'always', refetchOnWindowFocus: false })
}

export function useAreaWorkspaces(areaId: string) {
  return useQuery({
    queryKey: platformKeys.areaWorkspaces(areaId),
    queryFn: ({ signal }) => getAreaWorkspaces(areaId, signal),
    enabled: Boolean(areaId),
    staleTime: 0,
    refetchOnMount: 'always',
  })
}

function refreshAreas(client: Client) {
  return Promise.all([
    client.invalidateQueries({ queryKey: platformKeys.storageAreas }),
    client.invalidateQueries({ queryKey: platformKeys.mountedStorageFolders }),
    client.invalidateQueries({ queryKey: platformKeys.audit }),
  ])
}

export function useCreateStorageArea() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: components['schemas']['StorageAreaRequest']) => createStorageArea(input),
    onSettled: () => refreshAreas(client),
  })
}

export function useUpdateStorageArea(areaId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: components['schemas']['StorageAreaRequest']) => updateStorageArea(areaId, input),
    onSettled: () => refreshAreas(client),
  })
}

export function useDeleteStorageArea(areaId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => deleteStorageArea(areaId),
    onSettled: () => refreshAreas(client),
  })
}

export function useWorkspaceStorage(workspaceId: string) {
  const areas = useStorageAreas()
  const items = areas.data?.items ?? []
  const lists = useQueries({
    queries: items.map((area) => ({
      queryKey: platformKeys.areaWorkspaces(area.id),
      queryFn: ({ signal }: { signal: AbortSignal }) => getAreaWorkspaces(area.id, signal),
      staleTime: 0,
    })),
  })
  const index = lists.findIndex((list) => list.data?.items.some((item) => item.id === workspaceId))
  return {
    areas: items,
    area: index >= 0 ? items[index] : undefined,
    isPending: areas.isPending || lists.some((list) => list.isPending),
    error: areas.error ?? lists.find((list) => list.error)?.error,
  }
}

export function useRequestWorkspaceMove(workspaceId: string) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: { targetAreaId: string; maintenanceConfirmed: boolean }) => requestWorkspaceMove({ workspaceId, ...input }),
    onSuccess: () => client.invalidateQueries({ queryKey: platformKeys.audit }),
  })
}
export function useWorkspaceMove(moveId: string | null) {
  const visible = useVisibleTab()
  return useQuery({
    queryKey: platformKeys.workspaceMove(moveId ?? ''),
    queryFn: ({ signal }) => getWorkspaceMove(moveId!, signal),
    enabled: Boolean(moveId),
    staleTime: 0,
    refetchInterval: (query) => {
      const move = query.state.data
      if (!visible || !move || move.state === 'completed' || move.state === 'failed' || move.cleanupState === 'failed') return false
      return MOVE_POLL_MS
    },
    refetchIntervalInBackground: false,
  })
}

export function useRetryMoveCleanup(moveId: string | null) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => retryWorkspaceMoveCleanup(moveId!),
    onSettled: () => client.invalidateQueries({ queryKey: platformKeys.workspaceMove(moveId ?? '') }),
  })
}

export function useRefreshWorkspaceStorage() {
  const client = useQueryClient()
  return () => Promise.all([
    client.invalidateQueries({ queryKey: platformKeys.storageAreas }),
    client.invalidateQueries({ queryKey: platformKeys.storage }),
  ])
}
