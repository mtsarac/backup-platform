import { apiRequest, tenantPath } from '@/lib/api/client'
import { query } from '@/features/platform/api'
import { dayEndInstant, dayStartInstant } from '@/features/lists/day-range'
import type { ArtifactFilters, ArtifactList, BackupArtifact, BackupFileListRequest, BackupFileListResult, DownloadAvailability, DownloadStatus, PreparedDownload, ReplicaRepairOperation, StartReplicaRepairRequest, DeletionCheck } from './types'

export function listArtifacts(tenantId: string, { from, to, ...filters }: ArtifactFilters, signal: AbortSignal) {
  const bounds = { from: from ? dayStartInstant(from) : undefined, to: to ? dayEndInstant(to) : undefined }
  return apiRequest<ArtifactList>(`${tenantPath(tenantId, 'backup-artifacts')}${query({ ...filters, ...bounds })}`, { signal })
}

export function getArtifact(tenantId: string, id: string, signal: AbortSignal) {
  return apiRequest<BackupArtifact>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}`), { signal })
}

export function checkArtifactDeletion(tenantId: string, id: string, signal: AbortSignal) {
  return apiRequest<DeletionCheck>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/delete-check`), { signal })
}

export function deleteArtifact(tenantId: string, id: string, seenWarning?: string | null) {
  const seen = seenWarning ? `?seenWarning=${encodeURIComponent(seenWarning)}` : ''
  return apiRequest<BackupArtifact>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}${seen}`), { method: 'DELETE' })
}

export function cancelArtifactDeletion(tenantId: string, id: string) {
  return apiRequest<BackupArtifact>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/cancel-delete`), { method: 'POST' })
}

export function retryReplicaDeletion(tenantId: string, id: string, replicaId: string) {
  return apiRequest<BackupArtifact>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/replicas/${encodeURIComponent(replicaId)}/retry-delete`), { method: 'POST' })
}

export function abandonReplicaDeletion(tenantId: string, id: string, replicaId: string) {
  return apiRequest<BackupArtifact>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/replicas/${encodeURIComponent(replicaId)}/abandon-delete`), { method: 'POST' })
}

export function startReplicaRepair(tenantId: string, id: string, request: StartReplicaRepairRequest) {
  return apiRequest<ReplicaRepairOperation>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/repairs`), { method: 'POST', json: request })
}

export function cancelReplicaRepair(tenantId: string, id: string, repairId: string) {
  return apiRequest<ReplicaRepairOperation>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/repairs/${encodeURIComponent(repairId)}/cancel`), { method: 'POST' })
}

export function listReplicaRepairs(tenantId: string, id: string, signal?: AbortSignal) {
  return apiRequest<ReplicaRepairOperation[]>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/repairs`), { signal })
}

export function getDownloadAvailability(tenantId: string, id: string, signal: AbortSignal, shareId?: string) {
  const query = shareId ? `?shareId=${encodeURIComponent(shareId)}` : ''
  return apiRequest<DownloadAvailability>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/download-availability${query}`), {
    signal,
    ...(shareId ? { headers: { 'X-Share-Id': shareId } } : {}),
  })
}
export function prepareDownload(tenantId: string, id: string, replicaId?: string, decrypt?: boolean, shareId?: string) {
  const query = shareId ? `?shareId=${encodeURIComponent(shareId)}` : ''
  return apiRequest<PreparedDownload>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/downloads${query}`), {
    method: 'POST',
    ...(shareId ? { headers: { 'X-Share-Id': shareId } } : {}),
    json: {
      ...(replicaId ? { replicaId } : {}),
      ...(decrypt ? { decrypt: true } : {}),
      ...(shareId ? { shareId } : {}),
    },
  })
}
export function getDownloadStatus(tenantId: string, id: string, sessionId: string, signal: AbortSignal) {
  return apiRequest<DownloadStatus>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/downloads/${encodeURIComponent(sessionId)}`), { signal })
}

export function listBackupFiles(tenantId: string, id: string, request: BackupFileListRequest, signal?: AbortSignal) {
  return apiRequest<BackupFileListResult>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/files/list`), {
    method: 'POST',
    json: request,
    signal,
  })
}

export function prepareSelectionDownload(tenantId: string, id: string, paths: readonly string[]) {
  return apiRequest<PreparedDownload>(tenantPath(tenantId, `backup-artifacts/${encodeURIComponent(id)}/downloads`), {
    method: 'POST',
    json: { paths: [...paths] },
  })
}
