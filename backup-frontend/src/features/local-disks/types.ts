import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type LocalDisk = Schemas['LocalDiskResponse']
export type LocalDiskInput = Schemas['CreateLocalDiskRequest']
