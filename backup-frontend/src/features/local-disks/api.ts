import { apiRequest, tenantPath } from '@/lib/api/client'
import type { LocalDisk, LocalDiskInput } from './types'

const base = (tenantId: string, agentId: string) => tenantPath(tenantId, `agents/${encodeURIComponent(agentId)}/local-disks`)

export function getLocalDisks(tenantId: string, agentId: string, signal?: AbortSignal) {
  return apiRequest<LocalDisk[]>(base(tenantId, agentId), { signal })
}

export function createLocalDisk(tenantId: string, agentId: string, input: LocalDiskInput) {
  return apiRequest<LocalDisk>(base(tenantId, agentId), { method: 'POST', json: input })
}

export function deleteLocalDisk(tenantId: string, agentId: string, diskId: string) {
  return apiRequest<void>(`${base(tenantId, agentId)}/${encodeURIComponent(diskId)}`, { method: 'DELETE' })
}
