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

export async function pollUntilDone(tenantId: string, initial: FileBrowseStatus, signal?: AbortSignal): Promise<FileBrowseStatus> {
  if (signal?.aborted) throw new Error('Aborted')
  let status = initial
  const controller = new AbortController()
  let timedOut = false
  const deadline = setTimeout(() => { timedOut = true; controller.abort() }, FILE_BROWSE_TIMEOUT_MS)
  const cancel = () => controller.abort()
  signal?.addEventListener('abort', cancel, { once: true })
  try {
    while (status.status === 'pending' || status.status === 'claimed') {
      if (controller.signal.aborted) break
      const wait = Promise.withResolvers<void>()
      const pollTimer = setTimeout(wait.resolve, FILE_BROWSE_POLL_MS)
      const stopWait = () => { clearTimeout(pollTimer); wait.reject(new Error('Aborted')) }
      controller.signal.addEventListener('abort', stopWait, { once: true })
      try { await wait.promise } finally { controller.signal.removeEventListener('abort', stopWait) }
      if (controller.signal.aborted) break
      try {
        status = await getFileBrowse(tenantId, status.id ?? '', controller.signal)
      } catch (error) {
        if (timedOut) break
        throw error
      }
    }
    if (timedOut) return { ...status, status: 'failed', errorCode: 'timeout' }
    if (signal?.aborted) throw new Error('Aborted')
    return status
  } finally {
    clearTimeout(deadline)
    signal?.removeEventListener('abort', cancel)
  }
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
      const status = await pollUntilDone(tenantId, initial, controller.signal)
      if (status.status === 'failed' && status.errorCode === 'timeout') controller.abort()
      return status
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
