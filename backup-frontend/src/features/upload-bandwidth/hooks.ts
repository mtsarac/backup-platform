import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useTenant } from '@/features/tenancy/use-tenant'
import { assignBandwidthProfile, deleteBandwidthProfile, getBandwidthProfiles, getUploadBandwidth, saveBandwidthProfile, setUploadBandwidth } from './api'
import type { BandwidthTarget, TransferScheduleWindowDto, UploadBandwidth } from './types'
import { ApiError } from '@/lib/api/client'

export const uploadBandwidthQueryKeys = {
  all: (tenantId: string) => ['tenant', tenantId, 'upload-bandwidth'] as const,
  profiles: (tenantId: string) => ['tenant', tenantId, 'bandwidth-profiles'] as const,
}
const NO_PROFILE = '00000000-0000-0000-0000-000000000000'
const withoutEmptyProfile = <T extends { profileId?: string | null }>(entry: T): T => entry.profileId === NO_PROFILE ? { ...entry, profileId: null } : entry
const withoutEmptyProfiles = (data: UploadBandwidth): UploadBandwidth => ({ ...data, tenant: data.tenant && withoutEmptyProfile(data.tenant), agents: data.agents?.map(withoutEmptyProfile), jobs: data.jobs?.map(withoutEmptyProfile) })

export function useUploadBandwidth() {
  const { tenantId } = useTenant()
  return useQuery({ queryKey: uploadBandwidthQueryKeys.all(tenantId), queryFn: ({ signal }) => getUploadBandwidth(tenantId, signal), select: withoutEmptyProfiles })
}
async function assertUnchanged(tenantId: string, target: BandwidthTarget, key: 'bytesPerSecond' | 'profileId', was: number | string | null, next: number | string | null) {
  const data = await getUploadBandwidth(tenantId)
  const entry = target.scope === 'tenant' ? data.tenant : target.scope === 'agent' ? data.agents?.find(item => item.agentId === target.id) : data.jobs?.find(item => item.jobId === target.id)
  const now = (entry as Record<string, unknown> | null | undefined)?.[key] ?? null
  if (now !== was && now !== next) throw new ApiError(409, { error: 'setting_changed' })
}

export function useSetUploadBandwidth() {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  const invalidate = () => client.invalidateQueries({ queryKey: uploadBandwidthQueryKeys.all(tenantId) })
  return useMutation({ mutationFn: async ({ target, bytesPerSecond, was }: { target: BandwidthTarget; bytesPerSecond: number | null; was: number | null }) => {
    await assertUnchanged(tenantId, target, 'bytesPerSecond', was, bytesPerSecond)
    return setUploadBandwidth(tenantId, target, bytesPerSecond)
  }, onSuccess: invalidate, onError: invalidate })
}

export function useBandwidthProfiles() {
  const { tenantId } = useTenant()
  return useQuery({ queryKey: uploadBandwidthQueryKeys.profiles(tenantId), queryFn: ({ signal }) => getBandwidthProfiles(tenantId, signal) })
}

export function useSaveBandwidthProfile() {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: (profile: { id?: string; name: string; timeZoneId: string; windows: TransferScheduleWindowDto[] }) => {
      return saveBandwidthProfile(tenantId, profile)
    },
    onSuccess: () => {
      client.invalidateQueries({ queryKey: uploadBandwidthQueryKeys.profiles(tenantId) })
      client.invalidateQueries({ queryKey: uploadBandwidthQueryKeys.all(tenantId) })
    }
  })
}

export function useDeleteBandwidthProfile() {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: (profileId: string) => {
      return deleteBandwidthProfile(tenantId, profileId)
    },
    onSuccess: () => {
      client.invalidateQueries({ queryKey: uploadBandwidthQueryKeys.profiles(tenantId) })
      client.invalidateQueries({ queryKey: uploadBandwidthQueryKeys.all(tenantId) })
    }
  })
}

export function useAssignBandwidthProfile() {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: async ({ target, profileId, was }: { target: BandwidthTarget; profileId: string | null; was: string | null }) => {
      await assertUnchanged(tenantId, target, 'profileId', was, profileId)
      return assignBandwidthProfile(tenantId, target, profileId)
    },
    onSuccess: () => client.invalidateQueries({ queryKey: uploadBandwidthQueryKeys.all(tenantId) })
  })
}
