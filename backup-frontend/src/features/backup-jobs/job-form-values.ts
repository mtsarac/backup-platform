import { discoveredConfiguration } from '@/features/discovery/job-prefill'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import type { JobStep } from '@/features/backup-jobs/job-wizard-model'
import type { BackupConfiguration, BackupJob, FileBackupPolicy, RetentionPolicy, RetryPolicy, Schedule } from '@/features/backup-jobs/types'
import type { ScheduleModel } from '@/features/backup-jobs/schedule-model'

export interface JobValues {
  name: string; agentId: string; enabled: boolean; configuration: BackupConfiguration
  scheduled: boolean; schedule: Schedule; scheduleDraft: ScheduleModel | null; overlap: 'Skip' | 'Queue'; retry: RetryPolicy; retention: RetentionPolicy
  selected: string[]
  sourceMode: 'discovery' | 'manual'
  sourceKind: 'database' | 'files' | null
}
export interface JobDraft { values: JobValues; discovered: DiscoveryInstanceDetail | null; step: JobStep }
export interface JobPrefill { instance: DiscoveryInstanceDetail; databases: string[] }

export type Engine = BackupConfiguration['engine']
export const defaultFiles: FileBackupPolicy = { paths: ['.'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' }

const initialConfiguration: BackupConfiguration = { engine: 'mssql', database: '', host: '', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false, stagingReference: 'default', storagePrefix: '', destinations: [{ storageProvider: 'local', storageConnectionId: null, storageExecutionLocation: 'Agent', isPrimary: true }], requiredVerifiedReplicaCount: 1, copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Required' }
const initialSchedule: Schedule = { enabled: true, cronExpression: '0 2 * * *', timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, missedRunGraceSeconds: 1800, overlapPolicy: 'Skip' }
const initialRetry: RetryPolicy = { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 600, backoff: 'Exponential', jitter: 0.2 }
const initialRetention: RetentionPolicy = { enabled: true, keepForSeconds: 2592000, deleteGracePeriodSeconds: 86400 }

export function initialValues(job?: BackupJob, prefill?: JobPrefill): JobValues {
  const saved = job?.configuration
  return {
    name: job?.name ?? '', agentId: job?.agentId ?? prefill?.instance.agentId ?? '', enabled: job?.enabled ?? true,
    configuration: saved ?? (prefill?.databases.length ? discoveredConfiguration(initialConfiguration, prefill.instance, prefill.databases) : initialConfiguration),
    scheduled: job ? Boolean(job.schedule) : true, schedule: job?.schedule ?? initialSchedule, scheduleDraft: null, overlap: job?.overlapPolicy ?? 'Skip',
    retry: job?.retryPolicy ?? initialRetry, retention: job?.retention ?? initialRetention, selected: prefill?.databases ?? [], sourceMode: job ? 'manual' : 'discovery',
    sourceKind: job ? job.configuration.engine === 'file-system' ? 'files' : 'database' : prefill ? 'database' : null,
  }
}

export function hasNonStandardSettings(job: BackupJob) {
  const { configuration: c, schedule, retention } = job
  const standard = { ...initialConfiguration, ...engineDefaults[c.engine] }
  const hidden = ['stagingReference', 'storagePrefix', 'compressionPolicy', 'checksumPolicy', 'copyOnly'] as const
  const files = c.files && (c.files.includes.join() !== defaultFiles.includes.join() || c.files.excludes.length > 0 || c.files.symlinkPolicy !== defaultFiles.symlinkPolicy)
  return hidden.some(key => c[key] !== standard[key]) || Boolean(c.sourceSite) || Boolean(c.enforceThreeTwoOne) || Boolean(files)
    || Object.entries(initialRetry).some(([key, value]) => job.retryPolicy[key as keyof RetryPolicy] !== value) || job.overlapPolicy !== 'Skip'
    || (schedule != null && schedule.missedRunGraceSeconds !== initialSchedule.missedRunGraceSeconds)
    || (retention != null && retention.deleteGracePeriodSeconds !== initialRetention.deleteGracePeriodSeconds)
}

const sourceKeys = ['database', 'host', 'port', 'integratedSecurity', 'databaseCredentialReference', 'databaseLogin', 'files', 'copyOnly', 'checksumPolicy'] as const
type SourceFields = Pick<BackupConfiguration, (typeof sourceKeys)[number]>
export type EngineMemory = Partial<Record<Engine, SourceFields>>
const noLogin = { databaseCredentialReference: null, databaseLogin: null } as const
const engineDefaults: Record<Engine, SourceFields> = {
  mssql: { database: '', host: '', port: null, integratedSecurity: true, ...noLogin, files: null, copyOnly: true, checksumPolicy: 'Required' },
  postgres: { database: '', host: '', port: 5432, integratedSecurity: false, ...noLogin, files: null, copyOnly: false, checksumPolicy: 'Preferred' },
  'file-system': { database: '', host: 'localhost', port: null, integratedSecurity: true, ...noLogin, files: defaultFiles, copyOnly: true, checksumPolicy: 'Required' },
}

export function switchEngine(configuration: BackupConfiguration, memory: EngineMemory, engine: Engine) {
  const remembered: EngineMemory = { ...memory, [configuration.engine]: Object.fromEntries(sourceKeys.map(key => [key, configuration[key] ?? null])) as SourceFields }
  return { memory: remembered, configuration: { ...configuration, ...(remembered[engine] ?? engineDefaults[engine]), engine } }
}

export const resetSource = (configuration: BackupConfiguration): BackupConfiguration =>
  ({ ...configuration, ...engineDefaults[configuration.engine], encrypt: true, trustServerCertificate: false })

export const draftValues = (values: JobValues): JobValues =>
  values.configuration.databaseLogin ? { ...values, configuration: { ...values.configuration, databaseLogin: null } } : values
