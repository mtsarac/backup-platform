import { formatDateTime } from '@/lib/format'
import { statusLabel } from '@/lib/status'
import { tx } from '@/lib/i18n'
import type { BackupArtifact } from './types'

export function artifactState(artifact: { state: string; replicas: { status: string }[] }): string {
  if (artifact.state === 'Deleted') return 'Deleted'
  if (['DeletePending', 'Deleting'].includes(artifact.state) && artifact.replicas.some((replica) => replica.status === 'DeleteFailed')) return 'DeleteFailed'
  return artifact.state
}

export function retentionFact(artifact: {
  retentionExpiresAt?: string | null; retentionPinnedAt?: string | null; state: string
  replicas: readonly { verificationState: string }[]
}, protectionOwnRow = false): { label: string; value: string } {
  if (artifact.retentionExpiresAt) return { label: tx("Saklama süresi sonu"), value: formatDateTime(artifact.retentionExpiresAt) }
  if (artifact.retentionPinnedAt) return protectionOwnRow
    ? { label: tx("Saklama süresi sonu"), value: '-' }
    : { label: tx("Otomatik silme koruması"), value: tx("Etkin · {0}", { "0": formatDateTime(artifact.retentionPinnedAt) }) }
  if (artifact.state === 'Deleted') return { label: tx("Durum"), value: statusLabel('general', 'Deleted') }
  if (!artifact.replicas.some(replica => replica.verificationState === 'Verified')) return { label: tx("Saklama süresi sonu"), value: '-' }
  return { label: tx("Saklama süresi sonu"), value: tx('Otomatik silme kapalı') }
}

export function deletionInProgress(artifact: BackupArtifact): boolean {
  return ['DeletePending', 'Deleting', 'DeleteFailed'].includes(artifact.state)
}

export function deletionHasScheduledWork(artifact: BackupArtifact): boolean {
  return artifact.state !== 'Deleted' && artifact.replicas.some((replica) =>
    replica.status === 'DeletePending' || replica.status === 'Deleting' ||
    (replica.status === 'DeleteFailed' && replica.deleteNextAttemptAt !== null))
}

export function canCancelDeletion(artifact: BackupArtifact): boolean {
  if (artifact.cancelDeleteAllowed === false) return false
  return artifact.state !== 'Deleted'
    && artifact.replicas.some((replica) => replica.status === 'DeletePending')
    && artifact.replicas.every((replica) => replica.deleteAttempts === 0
      && !['Deleting', 'DeleteFailed', 'Deleted'].includes(replica.status))
}

export function deletionReason(reason?: string | null): string {
  if (reason === 'Manual') return tx('Yönetici tarafından istendi')
  if (reason === 'TenantDeleted') return tx('Çalışma alanı silindi')
  if (reason === 'RetentionExpired') return tx('Saklama süresi doldu')
  return '-'
}

export function artifactName(artifact: { id: string; databaseName?: string | null; jobName?: string | null }): string {
  return artifact.databaseName || artifact.jobName || artifact.id
}
