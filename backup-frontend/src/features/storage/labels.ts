import { tx } from '@/lib/i18n'
import type { AccountingMode } from './types'

export const accountingModeLabels: Record<AccountingMode, string> = {
  get LogicalArtifactBytes() { return tx("Logical") },
  get PhysicalReplicaBytes() { return tx("Physical") },
}

export const ownershipLabels: Record<string, string> = { get PlatformManaged() { return tx("Platform yönetimli") }, get TenantManaged() { return tx("Tenant yönetimli") } }

export function ownershipLabel(ownership: string): string {
  return Object.hasOwn(ownershipLabels, ownership) ? ownershipLabels[ownership]! : ownership
}
