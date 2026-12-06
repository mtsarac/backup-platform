import { tx } from '@/lib/i18n'
import { initialValues } from '@/features/backup-jobs/job-form-values'
import type { BackupDestination, BackupJobInput, RetentionPolicy } from '@/features/backup-jobs/types'
import type { EncryptionPolicy } from '@/features/artifact-encryption/types'
import type { Agent } from '@/features/agents/types'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import { supportsDiscovery } from '@/features/discovery/status'

export interface FirstBackupSettings { destinations: BackupDestination[]; scheduled: boolean; cronExpression: string; retention: RetentionPolicy; encryptionPolicy: EncryptionPolicy }
export interface FirstBackupItem { key: string; instance: DiscoveryInstanceDetail; database: string }

export const CAPABILITY_POLL_MS = 3000
export const awaitingCapabilities = (agents: readonly Agent[] | undefined) =>
  Boolean(agents) && !agents!.some(agent => supportsDiscovery(agent.capabilities)) && agents!.some(agent => agent.capabilities.length === 0 && !agent.capabilitiesReportedAt)

export const itemKey = (instanceId: string, database: string) => `${instanceId}|${database}`
export const autoJobName = (database: string) => tx('{0} veritabanı yedeği', { '0': database })

export function defaultSettings(): FirstBackupSettings {
  const { configuration, schedule, retention } = initialValues()
  return { destinations: configuration.destinations, scheduled: true, cronExpression: schedule.cronExpression, retention, encryptionPolicy: configuration.encryptionPolicy }
}

export function firstBackupJobInput(item: FirstBackupItem, name: string, settings: FirstBackupSettings): BackupJobInput {
  const values = initialValues(undefined, { instance: item.instance, databases: [item.database] })
  return {
    name, agentId: values.agentId, configuration: { ...values.configuration, destinations: settings.destinations, encryptionPolicy: settings.encryptionPolicy },
    retryPolicy: values.retry, overlapPolicy: values.overlap, enabled: values.enabled,
    schedule: settings.scheduled ? { ...values.schedule, cronExpression: settings.cronExpression, overlapPolicy: values.overlap } : null,
    retention: settings.retention,
  }
}
