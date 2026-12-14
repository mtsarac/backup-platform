import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { createLocalDisk, deleteLocalDisk, getLocalDisks } from './api'
import type { LocalDiskInput } from './types'

export const localDiskQueryKeys = {
  all: (tenantId: string, agentId: string) => ['tenant', tenantId, 'agents', agentId, 'local-disks'] as const,
}

export function useLocalDisks(agentId: string) {
  const { tenantId } = useTenant()
  return useQuery({
    queryKey: localDiskQueryKeys.all(tenantId, agentId),
    queryFn: ({ signal }) => getLocalDisks(tenantId, agentId, signal),
    enabled: Boolean(agentId),
  })
}

export function useCreateLocalDisk(agentId: string) {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: LocalDiskInput) => createLocalDisk(tenantId, agentId, input),
    onSuccess: () => client.invalidateQueries({ queryKey: localDiskQueryKeys.all(tenantId, agentId) }),
  })
}

export function useDeleteLocalDisk(agentId: string) {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: (diskId: string) => deleteLocalDisk(tenantId, agentId, diskId),
    onSuccess: () => client.invalidateQueries({ queryKey: localDiskQueryKeys.all(tenantId, agentId) }),
  })
}
