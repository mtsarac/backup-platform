import type { components } from '@/lib/api/generated'
import type { ListQueryParams } from '@/features/platform/types'

type Schemas = components['schemas']

export type ProviderAvailability = Schemas['StorageProviderAvailability']
export type ProviderTopology = NonNullable<Schemas['StorageTopology']>
export type ExecutionLocation = NonNullable<Schemas['BackupStorageExecutionLocation']>
export type ConnectionOwnership = Schemas['StorageOwnership']
export type ConfigFieldKind = Schemas['StorageFieldKind']
export type TestMode = Schemas['StorageTestMode']
export type TestStatus = Schemas['StorageTestStatus']

export const connectionOwnerships: readonly ConnectionOwnership[] = ['PlatformManaged', 'TenantManaged']

export type ConfigField = Schemas['StorageConfigFieldResponse']
export type SecretField = Schemas['StorageSecretFieldResponse']
export type ProviderDescriptor = Schemas['StorageProviderResponse']
export type ConnectionTest = Schemas['StorageTestSummaryResponse']
export type ConnectionPermissions = Schemas['StorageConnectionPermissionsResponse']
export type ConnectionView = Schemas['StorageConnectionResponse']
export type ConnectionTestResponse = Schemas['StorageConnectionTestResponse']
export type StorageCapacityHistoryEntry = Schemas['StorageCapacityHistoryEntry']
export type StorageCapacitySnapshot = Schemas['StorageCapacityResponse']

export type ConnectionConfiguration = ConnectionView['configuration']
export type SecretValues = Record<string, string>

export type TenantCreateConnectionInput = Pick<Schemas['CreateStorageConnectionRequest'], 'providerType' | 'name' | 'configuration' | 'secret'>
export type TenantUpdateConnectionInput = Pick<Schemas['UpdateStorageConnectionRequest'], 'name' | 'configuration'>
export type PlatformCreateConnectionInput = Schemas['CreateStorageConnectionRequest']
export type PlatformUpdateConnectionInput = Schemas['UpdateStorageConnectionRequest']

export interface PlatformConnectionFilters extends ListQueryParams {
  ownership?: ConnectionOwnership
  providerType?: string
  tenantId?: string
  enabled?: boolean
}
