import { useQuery } from '@tanstack/react-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { createFileBrowse, getFileBrowse } from './api'
import { FILE_BROWSE_POLL_MS, FILE_BROWSE_TIMEOUT_MS, type FileBrowseRequestInput, type FileBrowseStatus } from './types'

async function browseUntilDone(tenantId: string, agentId: string, input: FileBrowseRequestInput, signal: AbortSignal): Promise<FileBrowseStatus> {
  let status = await createFileBrowse(tenantId, agentId, input)
  const deadline = Date.now() + FILE_BROWSE_TIMEOUT_MS
  while (status.status === 'pending' || status.status === 'claimed') {
    if (signal.aborted) throw new Error('Aborted')
    if (Date.now() > deadline) return { ...status, status: 'failed', errorCode: 'timeout' }
    const { promise, resolve } = Promise.withResolvers<void>()
    setTimeout(resolve, FILE_BROWSE_POLL_MS)
    await promise
    if (signal.aborted) throw new Error('Aborted')
    status = await getFileBrowse(tenantId, status.id ?? '', signal)
  }
  return status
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
