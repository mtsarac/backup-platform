import type { ArtifactEncryption } from '@/features/artifact-encryption/types'
import type { ListQueryParams } from '@/features/platform/types'
import type { BackupMetadata } from './backup-metadata'

export type ReplicationStatus = 'Healthy' | 'Degraded' | 'InsufficientReplicas' | 'Unavailable'

export interface ReplicationDestination {
  storageProvider: string
  storageConnectionId: string | null
  isPrimary: boolean
  state: string
  failureCode: string | null
  failureReason: string | null
  objectMayRemain: boolean
  replicaId: string | null
  replicaStatus: string | null
}

export interface ReplicationHealth {
  requiredVerifiedReplicas: number
  verifiedReplicas: number
  destinationCount: number
  status: ReplicationStatus
  policySatisfied: boolean
  destinations: ReplicationDestination[]
}

export type ReplicaRepairStatus = 'Pending' | 'InProgress' | 'Succeeded' | 'Failed' | 'Cancelled'

export interface ReplicaRepairOperation {
  id: string
  artifactId: string
  storageConnectionId: string
  storageProvider: string
  sourceReplicaId: string | null
  targetReplicaId: string | null
  status: ReplicaRepairStatus
  failureCode: string | null
  failureReason: string | null
  transferredBytes: number
  totalBytes: number
  createdAt: string
  startedAt: string | null
  completedAt: string | null
  cancellationRequestedAt: string | null
  requestedByUserId: string | null
  attemptCount?: number
  maxAttempts?: number
  nextRetryAt?: string | null
  lastAttemptAt?: string | null
  lastFailureCode?: string | null
  isExhausted?: boolean
}

export interface StartReplicaRepairRequest {
  storageConnectionId?: string | null
  storageProvider?: string | null
}

export type ArtifactState = 'Available' | 'DeletePending' | 'Deleting' | 'DeleteFailed' | 'Deleted' | 'Unverified'

export interface BackupReplica {
  id: string
  storageProvider: string
  storageConnectionId: string
  storageTarget: string
  key: string
  sizeBytes: number
  checksum: string
  checksumAlgorithm: string
  verificationState: string
  verificationMethod: string
  createdAt: string
  verifiedAt: string | null
  status: string
  usable: boolean
  deleteRequestedAt: string | null
  deleteAfter: string | null
  deleteReason: string | null
  deletedAt: string | null
  deleteAttempts: number
  deleteFailureCode: string | null
  deleteNextAttemptAt: string | null
  deleteAbandonedAt?: string | null
  deletionExecutor: string
  waitingForAgent: boolean
}

export interface BackupArtifact {
  id: string
  tenantId?: string | null
  sizeBytes: number
  sourceChecksum: string
  artifactChecksum: string
  checksumAlgorithm: string
  createdAt: string
  replicas: BackupReplica[]
  state: string
  acceptedAt: string | null
  retentionExpiresAt: string | null
  retentionPinnedAt: string | null
  deleteAfter: string | null
  deleteReason: string | null
  runId: string | null
  jobId: string | null
  attemptId: string | null
  jobName?: string | null
  databaseName?: string | null
  agentName?: string | null
  sourcePaths?: string[] | null
  agentId?: string | null
  cancelDeleteAllowed?: boolean
  backupType?: string
  backupMetadata?: BackupMetadata | null
  replication?: ReplicationHealth | null
  encryption?: ArtifactEncryption | null
}

export interface ArtifactList {
  items: BackupArtifact[]
  totalCount: number
  page: number
  pageSize: number
}

export type ArtifactFilters = ListQueryParams & { page: number; pageSize: number; state?: ArtifactState | ''; from?: string; to?: string }
