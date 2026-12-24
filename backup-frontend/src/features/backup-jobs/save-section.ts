import { getBackupJob, changeBackupPlan, changeBackupRetention, saveBackupJob } from './api'
import type { JobValues } from './job-form-values'
import type { EditSection } from './job-wizard-model'
import type { BackupConfiguration, BackupJob } from './types'

export type SectionEdit = { section: EditSection; base: JobValues; values: JobValues }

const sourceKeys = ['database', 'host', 'port', 'integratedSecurity', 'databaseCredentialReference', 'databaseLogin', 'files', 'encrypt'] as const
const storageKeys = ['destinations', 'requiredVerifiedReplicaCount', 'sourceSite', 'enforceThreeTwoOne'] as const

const pick = <K extends keyof BackupConfiguration>(configuration: BackupConfiguration, keys: readonly K[]) =>
  Object.fromEntries(keys.map(key => [key, configuration[key] ?? null])) as Pick<BackupConfiguration, K>
const planOf = (values: JobValues) => values.plan.map(({ backupType, schedule }) => ({ backupType, schedule: { enabled: schedule.enabled, cronExpression: schedule.cronExpression, timeZone: schedule.timeZone, missedRunGraceSeconds: schedule.missedRunGraceSeconds } }))

const putConfiguration = (tenantId: string, job: BackupJob, name: string, configuration: BackupConfiguration) =>
  saveBackupJob(tenantId, { name, agentId: job.agentId, configuration, retryPolicy: job.retryPolicy, overlapPolicy: job.overlapPolicy, plan: null }, job.id, undefined, job.version)

export async function saveJobSection(tenantId: string, id: string, edit: SectionEdit): Promise<BackupJob> {
  const { section, base, values } = edit
  let job = await getBackupJob(tenantId, id)
  if (section === 'schedule') {
    return changeBackupPlan(tenantId, id, { entries: planOf(values), ...(values.confirmAnchor && job.configuration.copyOnly ? { confirmNextFullIsAnchor: true } : {}) }, job.version)
  }
  if (section === 'source') {
    return putConfiguration(tenantId, job, values.name, { ...job.configuration, ...pick(values.configuration, sourceKeys) })
  }
  if (section === 'storage') {
    return putConfiguration(tenantId, job, job.name, { ...job.configuration, ...pick(values.configuration, storageKeys) })
  }
  const encryption = values.configuration.encryptionPolicy
  const changesEncryption = encryption !== base.configuration.encryptionPolicy
  const changesRetention = JSON.stringify(values.retention) !== JSON.stringify(base.retention)
  let saved = job
  if (changesEncryption) saved = await putConfiguration(tenantId, job, job.name, { ...job.configuration, encryptionPolicy: encryption })
  if (changesRetention) {
    if (changesEncryption) job = await getBackupJob(tenantId, id)
    saved = await changeBackupRetention(tenantId, id, values.retention, job.version)
  }
  return saved
}
