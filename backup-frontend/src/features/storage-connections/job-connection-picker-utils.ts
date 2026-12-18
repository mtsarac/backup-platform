import { tx } from '@/lib/i18n'
import { ownershipLabel } from '@/features/storage/labels'
import type { BackupConfiguration, BackupDestination } from '@/features/backup-jobs/types'
import { connectionDisplayName, storageProviderLabel } from './labels'
import type { ConnectionView, ProviderDescriptor } from './types'

export function addedDestinations(destinations: readonly BackupDestination[], provider: ProviderDescriptor | undefined, providerType: string, connectionId: string | null, makePrimary = false): BackupDestination[] | null {
  if (!provider?.executionLocation) return null
  if (destinations.some(item => item.storageProvider === providerType && (item.storageConnectionId ?? null) === connectionId)) return null
  const added: BackupDestination = { storageProvider: providerType, storageConnectionId: connectionId, storageExecutionLocation: provider.executionLocation, isPrimary: true }
  if (!makePrimary) return [...destinations, { ...added, isPrimary: destinations.length === 0 }]
  if (destinations.length === 0) return [added]
  const selected = Math.max(0, destinations.findIndex(item => item.isPrimary))
  return destinations.map((item, index) => index === selected ? added : { ...item, isPrimary: false })
}
export function connectionUnavailableReason(connection: ConnectionView | undefined, provider: ProviderDescriptor | undefined): string | null {
  if (!connection) return tx('Bağlantı bulunamadı')
  if (connection.administrativelyDisabled) return tx('Platform kilidi')
  if (!connection.effectiveEnabled) return tx('Devre dışı')
  if (!provider) return tx('Desteklenmeyen hedef')
  if (connection.availability !== 'Available' || provider.availability !== 'Available') return tx('Sağlayıcı kullanılamıyor')
  if (!provider.executionLocation || !provider.topology || !provider.supportedOwnerships.includes(connection.ownership)) return tx('Desteklenmeyen hedef')
  return null
}

export function managedStorageDestination(connections: readonly ConnectionView[], providers: readonly ProviderDescriptor[]): BackupDestination | null {
  const connection = connections.find(item => item.providerType === 'central' && item.isDefault)
  const provider = providers.find(item => item.providerType === 'central')
  if (!connection || !provider?.executionLocation || connectionUnavailableReason(connection, provider)) return null
  return { storageProvider: 'central', storageConnectionId: connection.id, storageExecutionLocation: provider.executionLocation, isPrimary: true }
}

export function primaryDestination(configuration: BackupConfiguration): BackupDestination {
  return configuration.destinations.find(destination => destination.isPrimary) ?? configuration.destinations[0]!
}

export function resolveDestinationConnection(destination: BackupDestination, connections: readonly ConnectionView[]) {
  return connections.find(connection => destination.storageConnectionId
    ? connection.id === destination.storageConnectionId
    : connection.providerType === destination.storageProvider && connection.isDefault)
}

export function destinationName(destination: BackupDestination, connections: readonly ConnectionView[]) {
  const connection = resolveDestinationConnection(destination, connections)
  if (connection) return connectionDisplayName(connection)
  if (destination.storageConnectionId) return tx('Bağlantı bulunamadı')
  return destination.storageProvider === 'local' ? tx('Yerel disk') : storageProviderLabel(destination.storageProvider)
}

export function connectionOptions(connections: readonly ConnectionView[], providers: readonly ProviderDescriptor[], includeTenant = false) {
  return connections.map((connection) => {
    const unavailable = connectionUnavailableReason(connection, providers.find((provider) => provider.providerType === connection.providerType))
    return {
      id: connection.id,
      unavailable,
      label: [includeTenant ? connection.tenantName ?? tx('Tenant adı kullanılamıyor') : null, includeTenant ? connection.name : connectionDisplayName(connection), tx(connection.providerDisplayName), includeTenant || connection.ownership !== 'TenantManaged' ? ownershipLabel(connection.ownership) : null, unavailable ?? tx('Kullanılabilir')].filter(Boolean).join(' · '),
    }
  })
}
