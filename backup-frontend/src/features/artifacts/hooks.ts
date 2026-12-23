import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { abandonReplicaDeletion, retryReplicaDeletion, cancelArtifactDeletion, checkArtifactDeletion, deleteArtifact, getArtifact, listArtifacts, startReplicaRepair, getReplicaRepair, cancelReplicaRepair, listReplicaRepairs } from './api'
import { storageQueryKeys, useRefreshQuotaWhenFinished } from '@/features/storage/hooks'
import { ApiError } from '@/lib/api/client'
import { deletionHasScheduledWork } from './format'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import type { ArtifactFilters, BackupArtifact, StartReplicaRepairRequest, DeletionCheck } from './types'

export function useArtifacts(tenantId: string, filters: ArtifactFilters) {
  const query = useQuery({
    queryKey: ['tenant', tenantId, 'backup-artifacts', 'list', filters],
    queryFn: ({ signal }) => listArtifacts(tenantId, filters, signal),
    enabled: !filters.from || !filters.to || filters.from <= filters.to,
    placeholderData: keepPreviousData,
    refetchInterval: (query) => query.state.data?.items.some(deletionHasScheduledWork) ? 5000 : false,
  })
  useRefreshQuotaWhenFinished(tenantId, Boolean(query.data?.items.some(deletionHasScheduledWork)))
  return query
}

export function useArtifact(tenantId: string, id: string) {
  const query = useQuery({
    queryKey: ['tenant', tenantId, 'backup-artifacts', 'detail', id],
    queryFn: ({ signal }) => getArtifact(tenantId, id, signal),
    enabled: Boolean(id),
    refetchInterval: (query) => query.state.data && deletionHasScheduledWork(query.state.data) ? 5000 : false,
  })
  useRefreshQuotaWhenFinished(tenantId, Boolean(query.data && deletionHasScheduledWork(query.data)))
  return query
}

export function useArtifactActions(tenantId: string, id: string) {
  const queryClient = useQueryClient()
  async function updated(artifact: BackupArtifact) {
    queryClient.setQueryData(['tenant', tenantId, 'backup-artifacts', 'detail', id], artifact)
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-artifacts'] }),
      queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] }),
      queryClient.invalidateQueries({ queryKey: storageQueryKeys.quota(tenantId) }),
      ...(artifact.runId ? [queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-runs'] })] : []),
    ])
  }
  const requestDelete = useMutation({ mutationFn: (seenWarning?: string | null) => deleteArtifact(tenantId, id, seenWarning), onSuccess: updated })
  const cancelDelete = useMutation({ mutationFn: () => cancelArtifactDeletion(tenantId, id), onSuccess: updated })
  const abandonDelete = useMutation({ mutationFn: (replicaId: string) => abandonReplicaDeletion(tenantId, id, replicaId), onSuccess: updated })
  const retryDelete = useMutation({ mutationFn: (replicaId: string) => retryReplicaDeletion(tenantId, id, replicaId), onSuccess: updated })
  return { requestDelete, cancelDelete, abandonDelete, retryDelete }
}

export const isUnseenWarning = (error: unknown): error is ApiError =>
  error instanceof ApiError && (error.code === 'last_backup' || error.code === 'other_backups_unconfirmed')

export function useDeletionCheck(tenantId: string, id: string, open: boolean) {
  const queryClient = useQueryClient()
  const queryKey = ['tenant', tenantId, 'backup-artifacts', 'delete-check', id]
  const check = useQuery({
    queryKey,
    queryFn: ({ signal }) => checkArtifactDeletion(tenantId, id, signal),
    enabled: open,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  })
  function showRefusedWarning(error: unknown) {
    if (isUnseenWarning(error)) queryClient.setQueryData<DeletionCheck>(queryKey, { warning: error.code ?? null, reason: error.reason ?? null })
  }
  return { check, showRefusedWarning }
}

export function useReplicaRepair(tenantId: string, id: string) {
  const queryClient = useQueryClient()
  const startRepair = useMutation({
    mutationFn: (request: StartReplicaRepairRequest) => startReplicaRepair(tenantId, id, request),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-artifacts', 'detail', id] }),
        queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-artifacts', 'repairs', id] }),
      ])
    },
  })
  const cancelRepair = useMutation({
    mutationFn: (repairId: string) => cancelReplicaRepair(tenantId, id, repairId),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-artifacts', 'detail', id] }),
        queryClient.invalidateQueries({ queryKey: ['tenant', tenantId, 'backup-artifacts', 'repairs', id] }),
      ])
    },
  })
  return { startRepair, cancelRepair }
}

export function useRepairStatus(tenantId: string, artifactId: string, repairId: string | null) {
  return useQuery({
    queryKey: ['tenant', tenantId, 'backup-artifacts', 'repairs', artifactId, repairId],
    queryFn: ({ signal }) => getReplicaRepair(tenantId, artifactId, repairId!, signal),
    enabled: Boolean(repairId),
    refetchInterval: (query) => {
      const status = query.state.data?.status
      return status === 'Pending' || status === 'InProgress' ? 2000 : false
    },
  })
}

export function useArtifactRepairs(tenantId: string, artifactId: string) {
  return useQuery({
    queryKey: ['tenant', tenantId, 'backup-artifacts', 'repairs', artifactId],
    queryFn: ({ signal }) => listReplicaRepairs(tenantId, artifactId, signal),
    enabled: Boolean(tenantId && artifactId) && isFeatureEnabled('replicaRepair'),
    refetchInterval: (query) => {
      const active = query.state.data?.some((r) => r.status === 'Pending' || r.status === 'InProgress')
      return active ? 3000 : false
    },
  })
}
