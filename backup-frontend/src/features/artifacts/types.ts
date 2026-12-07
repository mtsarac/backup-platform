import type { components } from '@/lib/api/generated'
import type { ListQueryParams } from '@/features/platform/types'

type Schemas = components['schemas']

export type ReplicationStatus = 'Healthy' | 'Degraded' | 'InsufficientReplicas' | 'Unavailable'

export type ReplicationDestination = Schemas['BackupDestinationHealthView']
export type ReplicationHealth = Schemas['BackupReplicationView']
export type ReplicaRepairOperation = Schemas['ReplicaRepairOperationView']
export type StartReplicaRepairRequest = Schemas['StartReplicaRepairRequest']

export type ReplicaRepairStatus = 'Pending' | 'InProgress' | 'Succeeded' | 'Failed' | 'Cancelled'

export type ArtifactState = 'Available' | 'DeletePending' | 'Deleting' | 'DeleteFailed' | 'Deleted' | 'Unverified'

export type BackupReplica = Schemas['BackupReplicaView']
export type BackupArtifact = Schemas['BackupArtifactView']
export type ArtifactList = Schemas['PagedResultOfBackupArtifactView']
export type DownloadAvailability = Schemas['DownloadAvailability']
export type PreparedDownload = Schemas['PreparedDownload']
export type DownloadStatus = Schemas['DownloadStatus']
export type DownloadSignal = Schemas['DownloadSignal']

export type ArtifactFilters = ListQueryParams & { page: number; pageSize: number; state?: ArtifactState | ''; from?: string; to?: string }
