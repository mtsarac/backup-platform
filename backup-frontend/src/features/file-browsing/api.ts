import { apiRequest, tenantPath } from '@/lib/api/client'
import type { FileBrowseCreateDirectoryInput, FileBrowseRequestInput, FileBrowseStatus } from './types'

const path = (tenantId: string, resource: string) => tenantPath(tenantId, `file-browses/${resource}`)
const segment = encodeURIComponent

export const createFileBrowse = (tenantId: string, agentId: string, input: FileBrowseRequestInput) =>
  apiRequest<FileBrowseStatus>(path(tenantId, `agents/${segment(agentId)}`), {
    method: 'POST',
    json: { reference: input.reference ?? null, relativePath: input.relativePath ?? '', roots: input.roots ?? false },
  })

export const createFileBrowseDirectory = (tenantId: string, agentId: string, input: FileBrowseCreateDirectoryInput) =>
  apiRequest<FileBrowseStatus>(path(tenantId, `agents/${segment(agentId)}/directories`), {
    method: 'POST',
    json: { reference: input.reference, relativePath: input.relativePath ?? '', name: input.name },
  })

export const getFileBrowse = (tenantId: string, id: string, signal?: AbortSignal) =>
  apiRequest<FileBrowseStatus>(path(tenantId, segment(id)), { signal })
