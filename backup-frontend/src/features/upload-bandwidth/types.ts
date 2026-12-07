import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type BandwidthScope = 'tenant' | 'agent' | 'job'
export type UploadBandwidth = Schemas['UploadBandwidthResponse']
export type BandwidthTarget = { scope: 'tenant' } | { scope: 'agent' | 'job'; id: string }
export type TransferScheduleWindowDto = Schemas['TransferScheduleWindowDto']
export type BandwidthProfile = Schemas['BandwidthProfileView']
export type UploadBandwidthLimit = Schemas['UploadBandwidthLimitResponse']
export type UploadBandwidthAssignment = Schemas['UploadBandwidthAssignmentResponse']
export type SaveBandwidthProfileInput = Schemas['SaveBandwidthProfileRequest']
