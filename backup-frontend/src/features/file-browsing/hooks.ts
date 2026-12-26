import { useEffect, useRef } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { createFileBrowse, createFileBrowseDirectory, getFileBrowse } from './api'
import {
  FILE_BROWSE_POLL_MS,
  FILE_BROWSE_TIMEOUT_MS,
  type FileBrowseCreateDirectoryInput,
  type FileBrowseRequestInput,
  type FileBrowseStatus,
} from './types'

async function pollUntilDone(tenantId: string, initial: FileBrowseStatus, signal?: AbortSignal): Promise<FileBrowseStatus> {
  let status = initial
  const deadline = Date.now() + FILE_BROWSE_TIMEOUT_MS
  while (status.status === 'pending' || status.status === 'claimed') {
    if (signal?.aborted) throw new Error('Aborted')
    if (Date.now() > deadline) return { ...status, status: 'failed', errorCode: 'timeout' }
    const { promise, resolve } = Promise.withResolvers<void>()
    setTimeout(resolve, FILE_BROWSE_POLL_MS)
    await promise
    if (signal?.aborted) throw new Error('Aborted')
    status = await getFileBrowse(tenantId, status.id ?? '', signal)
  }
  return status
}

async function browseUntilDone(tenantId: string, agentId: string, input: FileBrowseRequestInput, signal: AbortSignal): Promise<FileBrowseStatus> {
  const initial = await createFileBrowse(tenantId, agentId, input)
  return pollUntilDone(tenantId, initial, signal)
}

export function useFileBrowse(agentId: string, input: FileBrowseRequestInput, enabled = true) {
  const { tenantId } = useTenant()
  const key = ['tenant', tenantId, 'file-browse', agentId, input.reference ?? '', input.relativePath ?? '', input.roots ?? false] as const
  return useQuery<FileBrowseStatus>({
    queryKey: key,
    queryFn: ({ signal }) => browseUntilDone(tenantId, agentId, input, signal),
    enabled: Boolean(agentId) && enabled,
    staleTime: 0,
    retry: false,
  })
}

export function useCreateFileBrowseDirectory(agentId: string) {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  const controllerRef = useRef<AbortController | null>(null)
  useEffect(() => () => { controllerRef.current?.abort() }, [])
  return useMutation<FileBrowseStatus, unknown, FileBrowseCreateDirectoryInput>({
    mutationFn: async (input) => {
      controllerRef.current?.abort()
      const controller = new AbortController()
      controllerRef.current = controller
      const initial = await createFileBrowseDirectory(tenantId, agentId, input)
      return pollUntilDone(tenantId, initial, controller.signal)
    },
    onSuccess: (status, input) => {
      if (status.status === 'completed') {
        void client.invalidateQueries({
          queryKey: ['tenant', tenantId, 'file-browse', agentId, input.reference, input.relativePath ?? '', false],
        })
      }
    },
  })
}
