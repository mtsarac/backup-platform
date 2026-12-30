import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type FileBrowseEntry = Schemas['FileBrowseEntry']
export type FileBrowseStatus = Schemas['FileBrowseStatus']

export interface FileBrowseRequestInput {
  reference?: string
  relativePath?: string
  roots?: boolean
}

export interface FileBrowseCreateDirectoryInput {
  reference: string
  relativePath?: string
  name: string
}

export const FILE_BROWSE_POLL_MS = 700
export const FILE_BROWSE_TIMEOUT_MS = 60_000
