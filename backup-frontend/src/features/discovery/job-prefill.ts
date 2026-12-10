import type { BackupConfiguration } from '@/features/backup-jobs/types'
import { databaseSelectable } from './status'
import type { DiscoveryInstanceDetail } from './types'

const engineDefaults = {
  mssql: { copyOnly: true, checksumPolicy: 'Required' },
  postgres: { copyOnly: false, checksumPolicy: 'Preferred' },
} as const

export function discoveredConfiguration(base: BackupConfiguration, instance: DiscoveryInstanceDetail, databases: readonly string[]): BackupConfiguration {
  const { credential } = instance
  const integratedSecurity = instance.engine === 'mssql' ? credential.integratedSecurity : false
  const host = instance.port == null ? (instance.engine === 'mssql' ? (instance.instanceName ? instance.host + '\\' + instance.instanceName : instance.host) : instance.host) : instance.host
  return {
    ...base, ...(instance.engine === 'mssql' ? engineDefaults.mssql : engineDefaults.postgres), engine: instance.engine === 'mssql' ? 'mssql' : 'postgres', host, port: instance.port,
    database: databases[0] ?? '', integratedSecurity, databaseCredentialReference: integratedSecurity ? null : credential.credentialReference,
    encrypt: credential.encrypt, trustServerCertificate: credential.trustServerCertificate,
  }
}

export const selectableNames = (instance: DiscoveryInstanceDetail, names: readonly string[]) =>
  names.filter(name => instance.databases.some(db => db.name === name && databaseSelectable(db, instance)))
