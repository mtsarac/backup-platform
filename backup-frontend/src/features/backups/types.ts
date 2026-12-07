import type { BackupConfiguration } from '@/features/backup-jobs/types'
import type { BackupArtifact, ReplicationHealth } from '@/features/artifacts/types'
import type { components } from '@/lib/api/generated'

export type BackupRunStatus = components['schemas']['BackupRunViewStatus']
export type BackupTrigger = components['schemas']['BackupTriggerView']

export type BackupRetryPolicy = components['schemas']['BackupRetryPolicyView']
export type BackupRetentionPolicy = components['schemas']['BackupRetentionPolicyView']
export type BackupAttempt = Omit<components['schemas']['BackupAttemptView'], 'artifacts' | 'replication'> & {
  artifacts: BackupArtifact[]
  replication?: ReplicationHealth | null
}
export type BackupRun = Omit<components['schemas']['BackupRunView'], 'configuration' | 'attempts' | 'replication'> & {
  configuration: Pick<BackupConfiguration, 'database' | 'engine' | 'host' | 'port' | 'destinations'>
  attempts: BackupAttempt[]
  replication?: ReplicationHealth | null
}

export interface BackupRunFilters {
  status?: string
  jobId?: string
  agentId?: string
  from?: string
  to?: string
  trigger?: BackupTrigger | ''
  page?: number
  pageSize?: number
  search?: string
  sort?: string
  dir?: 'asc' | 'desc'
}

export type BackupRunPage = Omit<components['schemas']['BackupRunPage'], 'items'> & { items: BackupRun[] }
