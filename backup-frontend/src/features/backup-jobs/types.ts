import type { EncryptionPolicy } from '@/features/artifact-encryption/types'
import type { components } from '@/lib/api/generated'
export type OptionPolicy = 'Disabled' | 'Preferred' | 'Required'
type Schemas = components['schemas']
type Execution = Schemas['BackupExecutionConfiguration']
export type BackupDestination = Required<Pick<Schemas['BackupDestinationContract'], 'storageProvider' | 'isPrimary'>> & Pick<Schemas['BackupDestinationContract'], 'storageConnectionId'> & { storageExecutionLocation: 'Agent' | 'Backend' }
export type DatabaseLogin = Schemas['DatabaseLoginInput']
export type FileBackupPolicy = Omit<Required<Schemas['BackupFileSelection']>, 'symlinkPolicy'> & { symlinkPolicy: 'Skip' | 'Preserve' }
export type BackupConfiguration =
  Required<Omit<Execution, 'engine' | 'checksumPolicy' | 'compressionPolicy' | 'encryptionPolicy' | 'destinations' | 'files' | 'databaseLogin' | 'enforceThreeTwoOne' | 'sourceSite'>>
  & Pick<Execution, 'databaseLogin' | 'enforceThreeTwoOne' | 'sourceSite'>
  & { engine: 'mssql' | 'postgres' | 'file-system'; checksumPolicy: OptionPolicy; compressionPolicy: OptionPolicy; encryptionPolicy: EncryptionPolicy; destinations: BackupDestination[]; files?: FileBackupPolicy | null }
export type RetryPolicy = components['schemas']['BackupRetryPolicyView']
export type RetentionPolicy = components['schemas']['BackupRetentionPolicyView']
export type BackupJob = Omit<components['schemas']['BackupJobView'], 'configuration'> & { configuration: BackupConfiguration }
export type BackupJobInput = Omit<Schemas['CreateBackupJobRequest'], 'configuration' | 'retryPolicy' | 'overlapPolicy' | 'schedule' | 'retention'> & { configuration: BackupConfiguration; retryPolicy: RetryPolicy; overlapPolicy: 'Skip' | 'Queue'; schedule: Schedule | null; retention?: RetentionPolicy | null }
export type Schedule = Omit<Schemas['BackupScheduleView'], 'overlapPolicy' | 'effectiveFrom' | 'nextOccurrenceAt'> & { overlapPolicy: 'Skip' | 'Queue'; effectiveFrom?: string; nextOccurrenceAt?: string | null }
export type Occurrence = components['schemas']['BackupOccurrenceView']
