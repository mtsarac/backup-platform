import { useTenantConnections } from '@/features/storage-connections/hooks'
import { destinationName } from '@/features/storage-connections/job-connection-picker-utils'
import type { FirstBackupSettings } from './first-backup-model'

export function useDestinationLabel(settings: FirstBackupSettings) {
  const connections = useTenantConnections()
  return destinationName(settings.destinations[0]!, connections.data?.items ?? [])
}
