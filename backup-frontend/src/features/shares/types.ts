import type { ServerListQuery } from '@/features/lists/server-list-query'
import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type ShareStatus = 'Active' | 'Expired' | 'Revoked'

export type BackupShareView = Schemas['BackupShareView']
export type CreatePlatformShareRequest = Schemas['CreatePlatformBackupShareRequest']
export type CreateShareRequest = Schemas['CreateBackupShareRequest']
export type ExtendShareRequest = Schemas['ExtendBackupShareRequest']
export type RevokeShareRequest = Schemas['RevokeBackupShareRequest']
export type DownloadAttemptView = Schemas['DownloadAttemptView']

export type DownloadAttemptQuery = ServerListQuery<Record<never, never>>

export type DownloadAttemptScope = { route: 'tenant'; tenantId: string } | { route: 'platform'; tenantId?: string }

export type AuditRetentionSettings = Schemas['AuditRetentionSettingsView']

export function canManageShare(share: BackupShareView, role?: string): boolean {
  if (share.status !== 'Active') return false
  if (role === 'PlatformAdmin') return true
  if (role === 'UserAdmin') {
    return share.createdByRole !== 'PlatformAdmin'
  }
  return false
}

export const MAX_SHARE_HOURS = 72
export const SHARE_DURATION_HOURS = [1, 24, 72] as const

export function extensionHours(share: Pick<BackupShareView, 'createdAtUtc' | 'expiresAtUtc'>): number[] {
  const room = (new Date(share.createdAtUtc).getTime() + MAX_SHARE_HOURS * 3_600_000 - new Date(share.expiresAtUtc).getTime()) / 3_600_000
  return SHARE_DURATION_HOURS.filter((hours) => hours <= room)
}

export function canExtendShare(share: BackupShareView, role?: string): boolean {
  return canManageShare(share, role) && extensionHours(share).length > 0
}
