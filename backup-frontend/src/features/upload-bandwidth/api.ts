import { apiRequest, tenantPath } from '@/lib/api/client'
import type { BandwidthProfile, BandwidthTarget, SaveBandwidthProfileInput, UploadBandwidth, UploadBandwidthAssignment, UploadBandwidthLimit } from './types'

const NO_PROFILE = '00000000-0000-0000-0000-000000000000'
const withoutEmptyProfile = <T extends { profileId?: string | null }>(entry: T): T => entry.profileId === NO_PROFILE ? { ...entry, profileId: null } : entry

export async function getUploadBandwidth(tenantId: string, signal?: AbortSignal) {
  const data = await apiRequest<UploadBandwidth>(tenantPath(tenantId, 'upload-bandwidth'), { signal })
  return { ...data, tenant: data.tenant && withoutEmptyProfile(data.tenant), agents: data.agents?.map(withoutEmptyProfile), jobs: data.jobs?.map(withoutEmptyProfile) }
}

function targetPath(tenantId: string, target: BandwidthTarget) {
  if (target.scope === 'tenant') return tenantPath(tenantId, 'upload-bandwidth/tenant')
  return tenantPath(tenantId, `upload-bandwidth/${target.scope}s/${encodeURIComponent(target.id)}`)
}

export const setUploadBandwidth = (tenantId: string, target: BandwidthTarget, bytesPerSecond: number | null, version?: string | null) =>
  apiRequest<UploadBandwidthLimit>(targetPath(tenantId, target), { method: 'PUT', json: { bytesPerSecond, ...(version != null ? { version } : {}) } })

export const getBandwidthProfiles = (tenantId: string, signal?: AbortSignal) =>
  apiRequest<BandwidthProfile[]>(tenantPath(tenantId, 'bandwidth-profiles'), { signal })

export const saveBandwidthProfile = (tenantId: string, profile: SaveBandwidthProfileInput & { id?: string }) =>
  profile.id
    ? apiRequest<BandwidthProfile>(tenantPath(tenantId, `bandwidth-profiles/${encodeURIComponent(profile.id)}`), { method: 'PUT', json: { name: profile.name, timeZoneId: profile.timeZoneId, windows: profile.windows } })
    : apiRequest<BandwidthProfile>(tenantPath(tenantId, 'bandwidth-profiles'), { method: 'POST', json: { name: profile.name, timeZoneId: profile.timeZoneId, windows: profile.windows } })

export const deleteBandwidthProfile = (tenantId: string, profileId: string) =>
  apiRequest<void>(tenantPath(tenantId, `bandwidth-profiles/${encodeURIComponent(profileId)}`), { method: 'DELETE' })

export const assignBandwidthProfile = (tenantId: string, target: BandwidthTarget, profileId: string | null, version?: string | null) =>
  apiRequest<UploadBandwidthAssignment>(`${targetPath(tenantId, target)}/profile`, { method: 'PUT', json: { profileId, ...(version != null ? { version } : {}) } })
