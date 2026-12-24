import { discoveredConfiguration } from '@/features/discovery/job-prefill'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import type { JobStep } from '@/features/backup-jobs/job-wizard-model'
import type { BackupConfiguration, BackupJob, BackupType, FileBackupPolicy, RetentionPolicy, RetryPolicy, Schedule } from '@/features/backup-jobs/types'
import type { ScheduleModel } from '@/features/backup-jobs/schedule-model'

export interface PlanEntryValues { backupType: BackupType; schedule: Schedule; draft: ScheduleModel | null }
export interface JobValues {
  name: string; agentId: string; enabled: boolean; configuration: BackupConfiguration
  plan: PlanEntryValues[]; overlap: 'Skip' | 'Queue'; retry: RetryPolicy; retention: RetentionPolicy
  selected: string[]
  sourceMode: 'discovery' | 'manual'
  sourceKind: 'database' | 'files' | null
  confirmAnchor: boolean
}
export interface JobDraft { values: JobValues; discovered: DiscoveryInstanceDetail | null; step: JobStep }
export interface JobPrefill { instance: DiscoveryInstanceDetail; databases: string[] }

export type Engine = BackupConfiguration['engine']
export const defaultFiles: FileBackupPolicy = { paths: [], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' }

const initialConfiguration: BackupConfiguration = { engine: 'mssql', database: '', host: '', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: true, trustServerCertificate: false, stagingReference: 'default', storagePrefix: '', destinations: [{ storageProvider: 'local', storageConnectionId: null, storageExecutionLocation: 'Agent', isPrimary: true }], requiredVerifiedReplicaCount: 1, copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Required' }
const initialSchedule: Schedule = { enabled: true, cronExpression: '0 2 * * *', timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone, missedRunGraceSeconds: 1800 }
const initialRetry: RetryPolicy = { maxAttempts: 3, initialDelaySeconds: 30, maxDelaySeconds: 600, backoff: 'Exponential', jitter: 0.2 }
const initialRetention: RetentionPolicy = { enabled: true, keepForSeconds: 2592000, deleteGracePeriodSeconds: 86400 }
export const typedDefaults: Record<'Differential' | 'TransactionLog', { cronExpression: string; missedRunGraceSeconds: number }> = {
  Differential: { cronExpression: '0 */6 * * *', missedRunGraceSeconds: 1800 },
  TransactionLog: { cronExpression: '*/15 * * * *', missedRunGraceSeconds: 900 },
}

export function defaultSchedule(backupType: BackupType, timeZone: string): Schedule {
  if (backupType === 'Full') return { ...initialSchedule, timeZone }
  return { enabled: true, timeZone, ...typedDefaults[backupType] }
}

export function entryOf(values: JobValues, backupType: BackupType): PlanEntryValues | undefined {
  return values.plan.find(entry => entry.backupType === backupType)
}

export function withEntry(values: JobValues, backupType: BackupType, patch: Partial<PlanEntryValues>): JobValues {
  return { ...values, plan: values.plan.map(entry => entry.backupType === backupType ? { ...entry, ...patch } : entry) }
}

export const planForEngine = (plan: PlanEntryValues[], engine: Engine): PlanEntryValues[] =>
  engine === 'mssql' ? plan : plan.filter(entry => entry.backupType === 'Full')
export const isChainPlan = (plan: PlanEntryValues[]) => plan.some(entry => entry.backupType !== 'Full' && entry.schedule.enabled)

export function initialValues(job?: BackupJob, prefill?: JobPrefill): JobValues {
  const saved = job?.configuration
  const plan: PlanEntryValues[] = job?.plan?.entries.length
    ? job.plan.entries.map(entry => ({ backupType: entry.backupType as BackupType, schedule: entry.schedule, draft: null }))
    : [{ backupType: 'Full', schedule: initialSchedule, draft: null }]
  return {
    name: job?.name ?? '', agentId: job?.agentId ?? prefill?.instance.agentId ?? '', enabled: job?.enabled ?? true,
    configuration: saved ?? (prefill?.databases.length ? discoveredConfiguration(initialConfiguration, prefill.instance, prefill.databases) : initialConfiguration),
    plan, overlap: job?.overlapPolicy ?? 'Skip',
    retry: job?.retryPolicy ?? initialRetry, retention: job?.retention ?? initialRetention, selected: prefill?.databases ?? [], sourceMode: job ? 'manual' : 'discovery',
    sourceKind: job ? job.configuration.engine === 'file-system' ? 'files' : 'database' : prefill ? 'database' : null,
    confirmAnchor: false,
  }
}

export function hasNonStandardSettings(job: BackupJob) {
  const { configuration: c, plan, retention } = job
  const standard = { ...initialConfiguration, ...engineDefaults[c.engine] }
  const hidden = ['stagingReference', 'storagePrefix', 'compressionPolicy', 'checksumPolicy', 'copyOnly'] as const
  const files = c.files && (c.files.includes.join() !== defaultFiles.includes.join() || c.files.excludes.length > 0 || c.files.symlinkPolicy !== defaultFiles.symlinkPolicy)
  return hidden.some(key => c[key] !== standard[key]) || Boolean(c.sourceSite) || Boolean(c.enforceThreeTwoOne) || Boolean(files)
    || Object.entries(initialRetry).some(([key, value]) => job.retryPolicy[key as keyof RetryPolicy] !== value) || job.overlapPolicy !== 'Skip'
    || (plan?.entries ?? []).some(entry => entry.schedule.missedRunGraceSeconds !== initialSchedule.missedRunGraceSeconds || entry.backupType !== 'Full')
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
