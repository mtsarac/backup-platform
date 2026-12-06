import { tx } from '@/lib/i18n'
import type { BackupArtifact } from './types'

type SourceFields = Pick<BackupArtifact, 'databaseName' | 'agentName' | 'backupMetadata'>

export function artifactSourceScope(artifact: Pick<BackupArtifact, 'sourcePaths'>): string | null {
  const paths = artifact.sourcePaths
  if (!paths || paths.length === 0) return null
  return paths.every(path => path === '.') ? tx('Tüm kaynak') : paths.join(', ')
}

export function artifactSourceType(artifact: Pick<BackupArtifact, 'backupMetadata'>): string | null {
  switch (artifact.backupMetadata?.engine) {
    case 'mssql': return tx('SQL Server')
    case 'postgres': return tx('PostgreSQL')
    case 'file-system': return tx('Dosya yedeği')
    default: return null
  }
}

export function artifactSource(artifact: SourceFields) {
  return { type: artifactSourceType(artifact), name: artifact.databaseName || null, agent: artifact.agentName || null }
}

export function artifactSourceLabel(artifact: SourceFields): string {
  const { type, name, agent } = artifactSource(artifact)
  return [type, name, agent].filter(Boolean).join(' · ')
}
